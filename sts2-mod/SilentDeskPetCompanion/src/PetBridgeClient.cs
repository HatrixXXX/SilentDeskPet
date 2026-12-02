using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SilentDeskPetCompanion;

public sealed class PetBridgeClient
{
    private const int QueueCapacity = 8;
    private readonly CompanionConfig config;
    private readonly object queueGate = new();
    private readonly object launchGate = new();
    private readonly object connectGate = new();
    private readonly Queue<(string Event, string? Detail)> pending = new();
    private Task<bool>? connectionTask;
    private bool workerRunning;
    private int exiting;
    private bool launchedByMod;
    private string pipeName = CompanionConfig.DefaultPipeName;

    public volatile bool LauncherMissing;
    public volatile bool Connected;
    public bool LaunchedByMod
    {
        get => Volatile.Read(ref launchedByMod);
        private set => Volatile.Write(ref launchedByMod, value);
    }

    public PetBridgeClient(CompanionConfig config) => this.config = config;

    public Task<bool> TryConnectOrLaunchAsync()
    {
        lock (connectGate)
        {
            if (Volatile.Read(ref exiting) != 0) return Task.FromResult(false);
            if (connectionTask is { IsCompleted: false }) return connectionTask;
            connectionTask = Task.Run(ConnectOrLaunch);
            return connectionTask;
        }
    }

    private bool ConnectOrLaunch()
    {
        try
        {
            string? launcherPath = config.ResolveLauncherPath(out string resolvedPipe);
            Volatile.Write(ref pipeName, resolvedPipe);
            if (TrySendSync("ping", null, 150) || IsPetRunning())
            {
                Connected = true;
                LauncherMissing = false;
                // Preserve ownership if Retry is pressed after this instance launched the pet.
                return true;
            }
            if (launcherPath == null)
            {
                LauncherMissing = true;
                Connected = false;
                return false;
            }

            LauncherMissing = false;
            if (config.AutoLaunch)
            {
                lock (launchGate)
                {
                    if (Volatile.Read(ref exiting) != 0) return false;
                    using Process? process = Process.Start(new ProcessStartInfo
                    {
                        FileName = launcherPath,
                        Arguments = "--launched-by-sts2",
                        WorkingDirectory = Path.GetDirectoryName(launcherPath) ?? "",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    if (process == null) return false;
                    LaunchedByMod = true;
                    Connected = true;
                    return true;
                }
            }
        }
        catch (Exception) { }
        Connected = false;
        return false;
    }

    private static bool IsPetRunning()
    {
        try
        {
            Process[] processes = Process.GetProcessesByName("SilentDeskPet");
            bool running = processes.Length != 0;
            foreach (Process process in processes) process.Dispose();
            return running;
        }
        catch (Exception) { return false; }
    }

    public void SendEvent(string eventName, string? detail = null)
    {
        if (!config.EnableEventReactions || Volatile.Read(ref exiting) != 0) return;
        lock (queueGate)
        {
            if (Volatile.Read(ref exiting) != 0) return;
            if (pending.Count >= QueueCapacity) pending.Dequeue();
            pending.Enqueue((eventName, detail));
            if (workerRunning) return;
            workerRunning = true;
            _ = Task.Run(DrainQueue);
        }
    }

    private void DrainQueue()
    {
        while (true)
        {
            (string Event, string? Detail) item;
            lock (queueGate)
            {
                if (Volatile.Read(ref exiting) != 0) pending.Clear();
                if (pending.Count == 0)
                {
                    workerRunning = false;
                    return;
                }
                item = pending.Dequeue();
            }
            Connected = TrySendSync(item.Event, item.Detail, 250);
        }
    }

    private bool TrySendSync(string eventName, string? detail, int timeoutMs)
    {
        try
        {
            // The deadline bounds both connection and write, including the exit notification.
            using var deadline = new CancellationTokenSource(timeoutMs);
            using var stream = new NamedPipeClientStream(".", Volatile.Read(ref pipeName),
                PipeDirection.Out, PipeOptions.Asynchronous);
            stream.ConnectAsync(timeoutMs, deadline.Token).GetAwaiter().GetResult();
            string json = detail == null
                ? JsonSerializer.Serialize(new { @event = eventName })
                : JsonSerializer.Serialize(new { @event = eventName, detail });
            byte[] bytes = Encoding.UTF8.GetBytes(json + "\n");
            stream.WriteAsync(bytes, 0, bytes.Length, deadline.Token).GetAwaiter().GetResult();
            stream.FlushAsync(deadline.Token).GetAwaiter().GetResult();
            return true;
        }
        catch (Exception) { return false; }
    }

    public void NotifyGameExiting()
    {
        if (Interlocked.Exchange(ref exiting, 1) != 0) return;
        lock (launchGate)
        {
            if (LaunchedByMod && config.AutoCloseWhenLaunchedByMod)
                TrySendSync("shutdown", null, 300);
        }
    }
}
