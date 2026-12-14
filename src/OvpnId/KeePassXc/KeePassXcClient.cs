using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NaCl;
using OvpnId.Localization;

namespace OvpnId.KeePassXc;

public static class KeePassXcClient
{
    private const int NonceLength = 24;
    private const int ClientIdLength = 24;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(120);

    private static readonly JsonSerializerOptions AssociationJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static Task<string> GetTotpAsync(string entryPath, CancellationToken cancellationToken = default)
    {
        return WithSessionAsync(entryPath, async (pipe, box, clientId, association, path, token) =>
        {
            var entry = await FindEntryAsync(pipe, box, clientId, association, path, token);
            var totp = await ReadTotpAsync(pipe, box, clientId, entry.Uuid, token);
            if (string.IsNullOrWhiteSpace(totp))
                throw new KeePassXcException(Strings.KeePassNoTotp);

            return totp;
        }, cancellationToken);
    }

    public static Task<KeePassCredentials> GetCredentialsAsync(string entryPath, CancellationToken cancellationToken = default)
    {
        return WithSessionAsync(entryPath, async (pipe, box, clientId, association, path, token) =>
        {
            var entry = await FindEntryAsync(pipe, box, clientId, association, path, token);
            if (entry.Password.Length == 0)
                throw new KeePassXcException(Strings.KeePassNoPassword);

            var totp = await ReadTotpAsync(pipe, box, clientId, entry.Uuid, token);
            if (string.IsNullOrWhiteSpace(totp))
                throw new KeePassXcException(Strings.KeePassNoTotp);

            return new KeePassCredentials(entry.Login, entry.Password, totp);
        }, cancellationToken);
    }

    private static async Task<T> WithSessionAsync<T>(
        string entryPath,
        Func<NamedPipeClientStream, Curve25519XSalsa20Poly1305, string, Association, string, CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        var path = entryPath.Trim().Trim('/');
        if (path.Length == 0)
            throw new KeePassXcException(Strings.KeePassPathMissing);

        var pipeName = "org.keepassxc.KeePassXC.BrowserServer_" + PipeUserName();
        await using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(ConnectTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            throw ChannelMissing();
        }
        catch (IOException)
        {
            throw ChannelMissing();
        }

        Curve25519XSalsa20Poly1305.KeyPair(out var sessionSecret, out var sessionPublic);
        var clientId = Convert.ToBase64String(Random(ClientIdLength));
        try
        {
            var hostPublic = await ExchangeKeysAsync(pipe, sessionPublic, clientId, cancellationToken);
            using var box = new Curve25519XSalsa20Poly1305(sessionSecret, hostPublic);

            var association = LoadAssociation();
            if (association is null || !await TestAssociateAsync(pipe, box, clientId, association, cancellationToken))
                association = await AssociateAsync(pipe, box, clientId, sessionPublic, cancellationToken);

            return await action(pipe, box, clientId, association, path, cancellationToken);
        }
        catch (KeePassXcException)
        {
            throw;
        }
        catch (JsonException)
        {
            throw new KeePassXcException(Strings.KeePassReadFailed);
        }
        catch (FormatException)
        {
            throw new KeePassXcException(Strings.KeePassReadFailed);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(sessionSecret);
        }
    }

    private static async Task<byte[]> ExchangeKeysAsync(
        NamedPipeClientStream pipe,
        byte[] sessionPublic,
        string clientId,
        CancellationToken cancellationToken)
    {
        var nonce = Random(NonceLength);
        await WriteAsync(pipe, new
        {
            action = "change-public-keys",
            publicKey = Convert.ToBase64String(sessionPublic),
            nonce = Convert.ToBase64String(nonce),
            clientID = clientId
        }, cancellationToken);

        using var response = await ReadAsync(pipe, cancellationToken);
        var root = response.RootElement;
        EnsureSuccess(root);
        var hostPublic = Convert.FromBase64String(RequireString(root, "publicKey"));
        if (hostPublic.Length != Curve25519XSalsa20Poly1305.PublicKeyLength)
            throw new KeePassXcException(Strings.KeePassReadFailed);

        return hostPublic;
    }

    private static async Task<bool> TestAssociateAsync(
        NamedPipeClientStream pipe,
        Curve25519XSalsa20Poly1305 box,
        string clientId,
        Association association,
        CancellationToken cancellationToken)
    {
        using var response = await SendEncryptedAsync(pipe, box, clientId, "test-associate", new
        {
            action = "test-associate",
            id = association.Id,
            key = association.IdKey
        }, cancellationToken);

        var root = response.RootElement;
        if (ReadError(root) is string error)
        {
            if (IsLocked(error) || IsDenied(error))
                throw new KeePassXcException(ToUserMessage(error));

            return false;
        }

        return IsSuccess(root);
    }

    private static async Task<Association> AssociateAsync(
        NamedPipeClientStream pipe,
        Curve25519XSalsa20Poly1305 box,
        string clientId,
        byte[] sessionPublic,
        CancellationToken cancellationToken)
    {
        Curve25519XSalsa20Poly1305.KeyPair(out var idSecret, out var idPublic);
        CryptographicOperations.ZeroMemory(idSecret);
        var idKey = Convert.ToBase64String(idPublic);

        using var response = await SendEncryptedAsync(pipe, box, clientId, "associate", new
        {
            action = "associate",
            key = Convert.ToBase64String(sessionPublic),
            idKey
        }, cancellationToken);

        var root = response.RootElement;
        EnsureSuccess(root);
        var association = new Association
        {
            Id = RequireString(root, "id"),
            IdKey = idKey
        };
        SaveAssociation(association);
        return association;
    }

    private static async Task<KeePassEntry> FindEntryAsync(
        NamedPipeClientStream pipe,
        Curve25519XSalsa20Poly1305 box,
        string clientId,
        Association association,
        string entryPath,
        CancellationToken cancellationToken)
    {
        using var response = await SendEncryptedAsync(pipe, box, clientId, "get-logins", new
        {
            action = "get-logins",
            url = "keepassxc://by-path/" + entryPath,
            keys = new[]
            {
                new { id = association.Id, key = association.IdKey }
            }
        }, cancellationToken);

        var root = response.RootElement;
        EnsureSuccess(root);
        if (!root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            throw new KeePassXcException(Strings.KeePassNotFound);

        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.TryGetProperty("uuid", out var uuid) && uuid.ValueKind == JsonValueKind.String)
            {
                var value = uuid.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                    return new KeePassEntry(ReadText(entry, "login"), ReadText(entry, "password"), value);
            }
        }

        throw new KeePassXcException(Strings.KeePassNoUuid);
    }

    private static string ReadText(JsonElement entry, string name)
    {
        if (!entry.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return "";

        return value.GetString() ?? "";
    }

    private static async Task<string> ReadTotpAsync(
        NamedPipeClientStream pipe,
        Curve25519XSalsa20Poly1305 box,
        string clientId,
        string uuid,
        CancellationToken cancellationToken)
    {
        using var response = await SendEncryptedAsync(pipe, box, clientId, "get-totp", new
        {
            action = "get-totp",
            uuid
        }, cancellationToken);

        var root = response.RootElement;
        EnsureSuccess(root);
        return RequireString(root, "totp");
    }

    private static async Task<JsonDocument> SendEncryptedAsync(
        NamedPipeClientStream pipe,
        Curve25519XSalsa20Poly1305 box,
        string clientId,
        string action,
        object inner,
        CancellationToken cancellationToken)
    {
        var nonce = Random(NonceLength);
        var plain = JsonSerializer.SerializeToUtf8Bytes(inner);
        var cipher = new byte[plain.Length + XSalsa20Poly1305.TagLength];
        box.Encrypt(cipher, plain, nonce);
        await WriteAsync(pipe, new
        {
            action,
            message = Convert.ToBase64String(cipher),
            nonce = Convert.ToBase64String(nonce),
            clientID = clientId
        }, cancellationToken);

        var outer = await ReadAsync(pipe, cancellationToken);
        var root = outer.RootElement;
        if (!HasMessage(root))
            return outer;

        var message = Convert.FromBase64String(root.GetProperty("message").GetString()!);
        if (message.Length < XSalsa20Poly1305.TagLength)
        {
            outer.Dispose();
            throw new KeePassXcException(Strings.KeePassDecryptFailed);
        }

        var decrypted = new byte[message.Length - XSalsa20Poly1305.TagLength];
        if (!box.TryDecrypt(decrypted, message, Increment(nonce)))
        {
            outer.Dispose();
            throw new KeePassXcException(Strings.KeePassDecryptFailed);
        }

        outer.Dispose();
        return JsonDocument.Parse(decrypted);
    }

    private static async Task WriteAsync(NamedPipeClientStream pipe, object message, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        await pipe.WriteAsync(bytes, cancellationToken);
        await pipe.FlushAsync(cancellationToken);
    }

    private static async Task<JsonDocument> ReadAsync(NamedPipeClientStream pipe, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ResponseTimeout);

        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        try
        {
            while (true)
            {
                var read = await pipe.ReadAsync(chunk, timeout.Token);
                if (read == 0)
                    throw new KeePassXcException(Strings.KeePassChannelClosed);

                buffer.Write(chunk, 0, read);
                var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
                var reader = new Utf8JsonReader(bytes, isFinalBlock: false, state: default);
                if (JsonDocument.TryParseValue(ref reader, out var document))
                    return document;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new KeePassXcException(Strings.KeePassTimeout);
        }
    }

    private static void EnsureSuccess(JsonElement root)
    {
        if (ReadError(root) is string error)
            throw new KeePassXcException(ToUserMessage(error));

        if (!IsSuccess(root))
            throw new KeePassXcException(Strings.KeePassDenied);
    }

    private static bool IsSuccess(JsonElement root)
    {
        if (!root.TryGetProperty("success", out var success))
            return false;

        return success.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => string.Equals(success.GetString(), "true", StringComparison.Ordinal),
            _ => false
        };
    }

    private static bool HasMessage(JsonElement root)
    {
        return root.TryGetProperty("message", out var message)
            && message.ValueKind == JsonValueKind.String
            && !string.IsNullOrEmpty(message.GetString());
    }

    private static string RequireString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new KeePassXcException(Strings.KeePassReadFailed);

        return value.GetString() ?? "";
    }

    private static string? ReadError(JsonElement root)
    {
        if (!root.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.String)
            return null;

        var text = error.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static string ToUserMessage(string error)
    {
        if (IsLocked(error))
            return Strings.KeePassLocked;
        if (IsDenied(error))
            return Strings.KeePassDenied;
        if (error.Contains("No logins found", StringComparison.OrdinalIgnoreCase))
            return Strings.KeePassNotFound;

        return error;
    }

    private static bool IsLocked(string error) =>
        error.Contains("Database not opened", StringComparison.OrdinalIgnoreCase);

    private static bool IsDenied(string error) =>
        error.Contains("cancelled", StringComparison.OrdinalIgnoreCase)
        || error.Contains("denied", StringComparison.OrdinalIgnoreCase);

    private static KeePassXcException ChannelMissing() =>
        new(Strings.KeePassChannelMissing);

    private static byte[] Increment(byte[] nonce)
    {
        var copy = (byte[])nonce.Clone();
        for (var i = 0; i < copy.Length; i++)
        {
            copy[i]++;
            if (copy[i] != 0)
                break;
        }

        return copy;
    }

    private static byte[] Random(int size)
    {
        var bytes = new byte[size];
        RandomNumberGenerator.Fill(bytes);
        return bytes;
    }

    private static string PipeUserName()
    {
        var name = Environment.GetEnvironmentVariable("USERNAME");
        return string.IsNullOrEmpty(name) ? Environment.UserName : name;
    }

    private static string AssociationPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OvpnId", "association.json");

    private static Association? LoadAssociation()
    {
        if (!File.Exists(AssociationPath))
            return null;

        var association = JsonSerializer.Deserialize<Association>(File.ReadAllText(AssociationPath), AssociationJson);
        if (association is null || string.IsNullOrWhiteSpace(association.Id) || string.IsNullOrWhiteSpace(association.IdKey))
            return null;

        return association;
    }

    private static void SaveAssociation(Association association)
    {
        var directory = Path.GetDirectoryName(AssociationPath)!;
        Directory.CreateDirectory(directory);
        File.WriteAllText(AssociationPath, JsonSerializer.Serialize(association, AssociationJson));
    }

    private sealed class Association
    {
        public string Id { get; set; } = "";
        public string IdKey { get; set; } = "";
    }

    private readonly record struct KeePassEntry(string Login, string Password, string Uuid);
}

public sealed class KeePassCredentials
{
    public KeePassCredentials(string login, string password, string totp)
    {
        Login = login;
        Password = password;
        Totp = totp;
    }

    public string Login { get; }
    public string Password { get; }
    public string Totp { get; }
}

public sealed class KeePassXcException : Exception
{
    public KeePassXcException(string message) : base(message)
    {
    }
}
