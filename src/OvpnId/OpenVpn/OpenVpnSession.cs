using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using OvpnId.Localization;

namespace OvpnId.OpenVpn;

public sealed class OpenVpnSession : IDisposable
{
    private static readonly TimeSpan ManagementConnectTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    private readonly object _writeLock = new();

    private ServiceProcess? _process;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private string _login = "";
    private string _password = "";
    private string _totp = "";
    private string _managementPassword = "";
    private int _commandsSent;
    private bool _authSent;
    private bool _challengeSent;
    private bool _sawConnected;
    private volatile bool _disconnectRequested;
    private int _finished;
    private int _disposed;

    public static string ExePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "OpenVPN",
        "bin",
        "openvpn.exe");

    public event Action<string>? LogLine;
    public event Action<ConnectionStatus>? StateChanged;

    public async Task StartAsync(string configPath, string login, string password, string totp, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(ExePath))
            throw new InvalidOperationException(string.Format(Strings.OpenVpnNotFound, ExePath));

        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
            throw new InvalidOperationException(Strings.MissingProfilePath);

        var directory = Path.GetDirectoryName(configPath);
        if (string.IsNullOrEmpty(directory))
            throw new InvalidOperationException(Strings.MissingProfilePath);

        _login = login;
        _password = password;
        _totp = totp;

        var port = FreePort();
        var managementPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        _managementPassword = managementPassword;
        var options = string.Join(' ',
            "--config", QuoteArg(configPath),
            "--management", "127.0.0.1", port.ToString(), "stdin",
            "--management-query-passwords",
            "--management-hold",
            "--management-signal",
            "--auth-retry", "interact",
            "--verb", "3",
            "--pull-filter", "ignore", "route-method");

        try
        {
            _process = await StartViaServiceAsync(directory, options, managementPassword + "\n", cancellationToken);
            try
            {
                await ConnectManagementAsync(port, cancellationToken);
                _ = ReadLoopAsync();
                _ = WatchExitAsync();
            }
            catch
            {
                Kill();
                try
                {
                    await _process.WaitForExitAsync(CancellationToken.None);
                }
                catch (InvalidOperationException)
                {
                }

                throw;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
    }

    public async Task DisconnectAsync()
    {
        _disconnectRequested = true;
        Send("signal SIGTERM");
        var process = _process;
        if (process is null)
            return;

        try
        {
            using var timeout = new CancellationTokenSource(StopTimeout);
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            Kill();
        }
        catch (InvalidOperationException)
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        try
        {
            _client?.Close();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
        }

        Kill();
        _process?.Dispose();
        _login = "";
        _password = "";
        _totp = "";
        _managementPassword = "";
    }

    private async Task ConnectManagementAsync(int port, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + ManagementConnectTimeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_process!.HasExited)
                throw new InvalidOperationException(Strings.OpenVpnExitedEarly);

            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
                throw new InvalidOperationException(Strings.OpenVpnManagementTimeout);

            _client?.Dispose();
            _client = new TcpClient();
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(remaining);
            try
            {
                await _client.ConnectAsync(IPAddress.Loopback, port, attempt.Token);
                _stream = _client.GetStream();
                return;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(100, cancellationToken);
            }
            catch (SocketException)
            {
                await Task.Delay(100, cancellationToken);
            }
        }
    }

    private async Task ReadLoopAsync()
    {
        var stream = _stream;
        if (stream is null)
            return;

        var pending = new List<byte>(256);
        var buffer = new byte[1024];
        try
        {
            while (Volatile.Read(ref _disposed) == 0)
            {
                var read = await stream.ReadAsync(buffer);
                if (read == 0)
                    break;

                for (var i = 0; i < read; i++)
                    pending.Add(buffer[i]);

                if (TakeManagementPrompt(pending))
                    Handle("ENTER PASSWORD:");

                while (true)
                {
                    var newline = pending.IndexOf((byte)'\n');
                    if (newline < 0)
                        break;

                    var line = Encoding.UTF8.GetString(pending.GetRange(0, newline).ToArray()).TrimEnd('\r');
                    pending.RemoveRange(0, newline + 1);
                    if (line.Length > 0)
                        Handle(line);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static readonly byte[] ManagementPrompt = "ENTER PASSWORD:"u8.ToArray();

    private static bool StartsWithManagementPrompt(List<byte> pending)
    {
        if (pending.Count < ManagementPrompt.Length)
            return false;

        for (var i = 0; i < ManagementPrompt.Length; i++)
        {
            if (pending[i] != ManagementPrompt[i])
                return false;
        }

        return true;
    }

    private static bool TakeManagementPrompt(List<byte> pending)
    {
        if (!StartsWithManagementPrompt(pending))
            return false;

        pending.RemoveRange(0, ManagementPrompt.Length);
        if (pending.Count > 0 && pending[0] == (byte)'\r')
            pending.RemoveAt(0);
        if (pending.Count > 0 && pending[0] == (byte)'\n')
            pending.RemoveAt(0);
        return true;
    }

    private void Handle(string line)
    {
        if (line.Equals("ENTER PASSWORD:", StringComparison.Ordinal))
        {
            if (_managementPassword.Length == 0)
                return;

            var managementPassword = _managementPassword;
            _managementPassword = "";
            Send(managementPassword);
            return;
        }

        if (line.StartsWith(">HOLD:", StringComparison.Ordinal))
        {
            SendStartupCommands();
            return;
        }

        if (line.StartsWith(">LOG:", StringComparison.Ordinal))
        {
            LogLine?.Invoke(FormatLog(line));
            return;
        }

        if (line.StartsWith(">FATAL:", StringComparison.Ordinal))
        {
            LogLine?.Invoke(line[7..]);
            return;
        }

        if (line.StartsWith(">STATE:", StringComparison.Ordinal))
        {
            var payload = line[7..];
            var comma = payload.IndexOf(',');
            if (comma < 0 || comma + 1 >= payload.Length)
                return;

            var rest = payload[(comma + 1)..];
            var next = rest.IndexOf(',');
            var name = (next < 0 ? rest : rest[..next]).Trim();
            if (name.Length == 0)
                return;

            if (name == "CONNECTED")
                _sawConnected = true;

            StateChanged?.Invoke(MapState(name));
            return;
        }

        if (!line.StartsWith(">PASSWORD:Need", StringComparison.Ordinal))
            return;

        if (line.Contains("'Auth'", StringComparison.Ordinal))
        {
            if (_authSent)
            {
                LogLine?.Invoke(Strings.PasswordPromptRepeated);
                return;
            }

            _authSent = true;
            var challenged = line.Contains("SC:", StringComparison.Ordinal);
            var password = challenged
                ? "SCRV1:" + ToBase64(_password) + ":" + ToBase64(_totp)
                : _password;
            WriteCommands(
                "username \"Auth\" " + Quote(_login),
                "password \"Auth\" " + Quote(password));
            _login = "";
            _password = "";
            if (challenged)
                _totp = "";
            return;
        }

        if (!line.Contains("'static-challenge'", StringComparison.Ordinal))
            return;

        if (_challengeSent)
        {
            LogLine?.Invoke(Strings.PasswordPromptRepeated);
            return;
        }

        _challengeSent = true;
        Send("password \"static-challenge\" " + Quote(_totp));
        _totp = "";
    }

    private async Task WatchExitAsync()
    {
        var process = _process;
        if (process is null)
            return;

        try
        {
            await process.WaitForExitAsync(CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (Interlocked.Exchange(ref _finished, 1) != 0)
            return;

        var code = 1;
        try
        {
            code = process.ExitCode;
        }
        catch (InvalidOperationException)
        {
        }

        var state = _disconnectRequested || (code == 0 && _sawConnected)
            ? ConnectionStatus.Disconnected
            : ConnectionStatus.Error;
        StateChanged?.Invoke(state);
    }

    private void SendStartupCommands()
    {
        if (Interlocked.Exchange(ref _commandsSent, 1) != 0)
            return;

        WriteCommands("state on", "log on", "hold release");
    }

    private void WriteCommands(params string[] commands)
    {
        var stream = _stream;
        if (stream is null)
            return;

        var bytes = Encoding.UTF8.GetBytes(string.Join('\n', commands) + "\n");
        lock (_writeLock)
        {
            try
            {
                stream.Write(bytes);
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void Send(string command)
    {
        var stream = _stream;
        if (stream is null)
            return;

        var bytes = Encoding.UTF8.GetBytes(command + "\n");
        lock (_writeLock)
        {
            try
            {
                stream.Write(bytes);
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void Kill()
    {
        var process = _process;
        if (process is null)
            return;

        try
        {
            process.Kill();
        }
        catch (InvalidOperationException)
        {
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    private static string FormatLog(string line)
    {
        var payload = line[5..];
        var first = payload.IndexOf(',');
        var second = first < 0 ? -1 : payload.IndexOf(',', first + 1);
        if (first <= 0 || second <= first || !long.TryParse(payload[..first], out var unix))
            return payload;

        try
        {
            var time = DateTimeOffset.FromUnixTimeSeconds(unix).ToLocalTime();
            return $"{time:yyyy-MM-dd HH:mm:ss} {payload[(second + 1)..]}";
        }
        catch (ArgumentOutOfRangeException)
        {
            return payload[(second + 1)..];
        }
    }

    private static ConnectionStatus MapState(string state) => state switch
    {
        "CONNECTED" => ConnectionStatus.Connected,
        "RECONNECTING" => ConnectionStatus.Reconnecting,
        "EXITING" => ConnectionStatus.Disconnecting,
        _ => ConnectionStatus.Connecting,
    };

    private static string ToBase64(string value) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    private static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static async Task<ServiceProcess> StartViaServiceAsync(
        string workdir,
        string options,
        string stdin,
        CancellationToken cancellationToken)
    {
        using var pipe = new NamedPipeClientStream(".", @"openvpn\service", PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(3000, cancellationToken);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException(Strings.InteractiveServiceNotRunning);
        }

#pragma warning disable CA1416
        pipe.ReadMode = PipeTransmissionMode.Message;
#pragma warning restore CA1416
        var message = Encoding.Unicode.GetBytes(workdir + "\0" + options + "\0" + stdin + "\0");
        try
        {
            await pipe.WriteAsync(message, cancellationToken);
            await pipe.FlushAsync(cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(message);
        }

        var buffer = new byte[8192];
        var read = await pipe.ReadAsync(buffer, cancellationToken);
        if (read < 2)
            throw new InvalidOperationException(Strings.ServiceNoResponse);

        var parts = Encoding.Unicode.GetString(buffer, 0, read).TrimEnd('\0').Split('\n');
        if (parts.Length < 3)
            throw new InvalidOperationException(Strings.ServiceBadResponse);

        if (!parts[0].Trim().Equals("0x00000000", StringComparison.OrdinalIgnoreCase))
        {
            var detail = parts[2].Trim();
            if (detail.Length == 0)
                detail = parts[1].Trim();
            throw new InvalidOperationException(detail.Length == 0 ? Strings.ServiceRejected : detail);
        }

        var pidText = parts[1].Trim();
        if (pidText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            pidText = pidText[2..];

        var pid = int.Parse(pidText, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return ServiceProcess.Open(pid);
    }

    private static string QuoteArg(string value)
    {
        if (value.IndexOfAny([' ', '\t', '"']) < 0)
            return value;

        return "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class ServiceProcess : IDisposable
    {
        private const uint Access = 0x0400 | 0x0010 | 0x0001 | 0x00100000;
        private const uint StillActive = 259;

        private readonly SafeProcessHandle _handle;
        private readonly ProcessWaitHandle _wait;

        private ServiceProcess(SafeProcessHandle handle)
        {
            _handle = handle;
            _wait = new ProcessWaitHandle(handle);
        }

        public static ServiceProcess Open(int pid)
        {
            var raw = OpenProcess(Access, false, pid);
            if (raw == IntPtr.Zero)
                throw new Win32Exception();

            return new ServiceProcess(new SafeProcessHandle(raw, true));
        }

        public bool HasExited => ExitCodeOrActive() != StillActive;

        public int ExitCode
        {
            get
            {
                var code = ExitCodeOrActive();
                if (code == StillActive)
                    throw new InvalidOperationException(Strings.OpenVpnStillRunning);

                return (int)code;
            }
        }

        public async Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var registration = ThreadPool.RegisterWaitForSingleObject(
                _wait,
                static (state, timedOut) =>
                {
                    if (!timedOut)
                        ((TaskCompletionSource)state!).TrySetResult();
                },
                done,
                Timeout.Infinite,
                true);

            await using var cancel = cancellationToken.UnsafeRegister(
                static state => ((TaskCompletionSource)state!).TrySetCanceled(),
                done);
            try
            {
                await done.Task;
            }
            finally
            {
                registration.Unregister(null);
            }
        }

        public void Kill()
        {
            if (!HasExited)
                TerminateProcess(_handle, 1);
        }

        public void Dispose()
        {
            _wait.Dispose();
            _handle.Dispose();
        }

        private uint ExitCodeOrActive()
        {
            if (!GetExitCodeProcess(_handle, out var code))
                throw new Win32Exception();

            return code;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(SafeProcessHandle handle, out uint exitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(SafeProcessHandle handle, uint exitCode);
    }

    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(SafeProcessHandle process)
        {
            SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
        }
    }
}
