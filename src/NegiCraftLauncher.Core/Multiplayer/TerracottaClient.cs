using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NegiCraftLauncher.Core.Multiplayer;

/// <summary>
/// Manages an unmodified Terracotta child process and talks to its loopback HTTP API.
/// Always bypasses system/configured proxies because requests only target <c>127.0.0.1</c>.
/// </summary>
public sealed class TerracottaClient : IDisposable
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly HttpClient _http;
    private Process? _process;
    private int _port;
    private bool _disposed;

    public bool IsRunning => _port > 0 && (_process is null || !_process.HasExited);

    public int Port => _port;

    public TerracottaClient()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(8),
        };
    }

    public async Task EnsureStartedAsync(CancellationToken ct = default)
    {
        if (IsRunning)
        {
            try
            {
                await GetStateAsync(ct).ConfigureAwait(false);
                return;
            }
            catch
            {
                await StopAsync().ConfigureAwait(false);
            }
        }

        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsRunning) return;

            var exe = TerracottaManager.FindExecutable()
                ?? throw new FileNotFoundException("Terracotta executable is not installed.");

            var portFile = Path.Combine(Path.GetTempPath(), $"ncl-terracotta-{Guid.NewGuid():N}.json");
            try
            {
                var argMode = OperatingSystem.IsWindows() ? "--hmcl2" : "--hmcl";
                var psi = new ProcessStartInfo(exe)
                {
                    WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory,
                    UseShellExecute = false,
                    // Terracotta is built with windows_subsystem = "windows" (no console flash),
                    // and CreateNoWindow = true can suppress Windows Firewall's "Query User"
                    // prompt and cause a silent Block rule.
                    CreateNoWindow = false,
                };
                psi.ArgumentList.Add(argMode);
                psi.ArgumentList.Add(portFile);

                var proc = Process.Start(psi)
                    ?? throw new InvalidOperationException("Failed to start Terracotta process.");
                _process = proc;

                var deadline = Environment.TickCount64 + (long)StartupTimeout.TotalMilliseconds;
                while (Environment.TickCount64 < deadline)
                {
                    ct.ThrowIfCancellationRequested();

                    if (File.Exists(portFile))
                    {
                        var text = await ReadSharedTextAsync(portFile, ct).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            using var doc = JsonDocument.Parse(text);
                            if (doc.RootElement.TryGetProperty("port", out var portProp) &&
                                portProp.TryGetInt32(out var port) && port > 0)
                            {
                                _port = port;
                                return;
                            }
                        }
                    }

                    if (proc.HasExited)
                        throw new InvalidOperationException($"Terracotta exited unexpectedly (code {proc.ExitCode}).");

                    await Task.Delay(120, ct).ConfigureAwait(false);
                }

                await StopCoreAsync().ConfigureAwait(false);
                throw new TimeoutException("Timed out waiting for Terracotta local HTTP API.");
            }
            finally
            {
                try { if (File.Exists(portFile)) File.Delete(portFile); } catch { }
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<TerracottaState> GetStateAsync(CancellationToken ct = default)
    {
        var port = _port;
        if (port <= 0) throw new InvalidOperationException("Terracotta is not running.");

        using var response = await _http.GetAsync($"http://127.0.0.1:{port}/state/", ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseState(json);
    }

    public async Task SetWaitingAsync(CancellationToken ct = default)
    {
        var port = _port;
        if (port <= 0) return;

        using var response = await _http.GetAsync($"http://127.0.0.1:{port}/state/ide", ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    public async Task StartHostingAsync(
        string? roomCode = null,
        string? playerName = null,
        IReadOnlyList<string>? publicNodes = null,
        CancellationToken ct = default)
    {
        await EnsureStartedAsync(ct).ConfigureAwait(false);
        var query = BuildQuery(roomCode, playerName, publicNodes);
        using var response = await _http.GetAsync($"http://127.0.0.1:{_port}/state/scanning{query}", ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    public async Task StartGuestingAsync(
        string roomCode,
        string? playerName = null,
        IReadOnlyList<string>? publicNodes = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(roomCode))
            throw new ArgumentException("Room code is required.", nameof(roomCode));

        await EnsureStartedAsync(ct).ConfigureAwait(false);
        var query = BuildQuery(roomCode.Trim(), playerName, publicNodes);
        using var response = await _http.GetAsync($"http://127.0.0.1:{_port}/state/guesting{query}", ct)
            .ConfigureAwait(false);

        if (response.StatusCode == System.Net.HttpStatusCode.BadRequest)
            throw new InvalidOperationException("INVALID_ROOM_CODE");

        response.EnsureSuccessStatusCode();
    }

    public async Task StopAsync()
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task StopCoreAsync()
    {
        var port = _port;
        var proc = _process;
        _port = 0;
        _process = null;

        if (port > 0)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _http.GetAsync($"http://127.0.0.1:{port}/panic?peaceful=true", cts.Token)
                    .ConfigureAwait(false);
            }
            catch { }
        }

        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    if (!proc.WaitForExit(1500))
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(1000);
                    }
                }
            }
            catch { }
            finally
            {
                proc.Dispose();
            }
        }
    }

    public void StopSynchronously()
    {
        var port = _port;
        var proc = _process;
        _port = 0;
        _process = null;

        if (port > 0)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(900));
                _http.GetAsync($"http://127.0.0.1:{port}/panic?peaceful=true", cts.Token)
                    .GetAwaiter().GetResult();
            }
            catch { }
        }

        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited && !proc.WaitForExit(800))
                    proc.Kill(entireProcessTree: true);
            }
            catch { }
            finally
            {
                proc.Dispose();
            }
        }
    }

    private static string BuildQuery(
        string? roomCode,
        string? playerName,
        IReadOnlyList<string>? publicNodes)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(roomCode))
            parts.Add($"room={Uri.EscapeDataString(roomCode.Trim())}");
        if (!string.IsNullOrWhiteSpace(playerName))
            parts.Add($"player={Uri.EscapeDataString(playerName.Trim())}");
        if (publicNodes is not null)
        {
            foreach (var node in publicNodes)
            {
                var trimmed = node?.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                    parts.Add($"public_nodes={Uri.EscapeDataString(trimmed)}");
            }
        }

        return parts.Count == 0 ? "" : "?" + string.Join("&", parts);
    }

    private static TerracottaState ParseState(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var rawState = root.TryGetProperty("state", out var sp) ? sp.GetString() : "waiting";
        var index = root.TryGetProperty("index", out var ip) && ip.TryGetInt64(out var idx) ? idx : 0;
        var room = root.TryGetProperty("room", out var rp) ? rp.GetString() : null;
        var url = root.TryGetProperty("url", out var up) ? up.GetString() : null;

        var difficulty = TerracottaDifficulty.Unknown;
        if (root.TryGetProperty("difficulty", out var dp))
        {
            difficulty = dp.GetString() switch
            {
                "EASIEST" => TerracottaDifficulty.Easiest,
                "SIMPLE" => TerracottaDifficulty.Simple,
                "MEDIUM" => TerracottaDifficulty.Medium,
                "TOUGH" => TerracottaDifficulty.Tough,
                _ => TerracottaDifficulty.Unknown,
            };
        }

        var exceptionKind = TerracottaExceptionKind.Unknown;
        if (root.TryGetProperty("type", out var tp) && tp.TryGetInt32(out var typeNum))
        {
            exceptionKind = Enum.IsDefined(typeof(TerracottaExceptionKind), typeNum)
                ? (TerracottaExceptionKind)typeNum
                : TerracottaExceptionKind.Unknown;
        }

        var profiles = new List<TerracottaProfile>();
        if (root.TryGetProperty("profiles", out var pp) && pp.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in pp.EnumerateArray())
            {
                var machineId = item.TryGetProperty("machine_id", out var mp) ? mp.GetString() ?? "" : "";
                var name = item.TryGetProperty("name", out var np) ? np.GetString() ?? "" : "";
                var vendor = item.TryGetProperty("vendor", out var vp) ? vp.GetString() ?? "" : "";
                var kind = item.TryGetProperty("kind", out var kp) ? kp.GetString() ?? "GUEST" : "GUEST";
                profiles.Add(new TerracottaProfile(machineId, name, vendor, kind));
            }
        }

        var kindEnum = rawState switch
        {
            "host-scanning" => TerracottaStateKind.HostScanning,
            "host-starting" => TerracottaStateKind.HostStarting,
            "host-ok" => TerracottaStateKind.HostOk,
            "guest-connecting" => TerracottaStateKind.GuestConnecting,
            "guest-starting" => TerracottaStateKind.GuestStarting,
            "guest-ok" => TerracottaStateKind.GuestOk,
            "exception" => TerracottaStateKind.Exception,
            _ => TerracottaStateKind.Waiting,
        };

        return new TerracottaState(kindEnum, index, room, url, difficulty, exceptionKind, profiles);
    }

    private static async Task<string?> ReadSharedTextAsync(string path, CancellationToken ct)
    {
        try
        {
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopSynchronously();
        _http.Dispose();
        _lifecycleGate.Dispose();
    }
}
