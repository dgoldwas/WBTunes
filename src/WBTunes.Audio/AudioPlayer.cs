using System.Diagnostics;
using System.Globalization;
using NAudio.Wave;

namespace WBTunes.Audio;

public sealed class PlaybackCompletedEventArgs(string sourcePath, long playbackId, TimeSpan playedDuration, TimeSpan duration) : EventArgs
{
    public string SourcePath { get; } = sourcePath;
    public long PlaybackId { get; } = playbackId;
    public TimeSpan PlayedDuration { get; } = playedDuration;
    public TimeSpan Duration { get; } = duration;
    // Any natural end counts, including scrubbing to the end and letting it run out.
    // Next, Stop, and starting another track raise no completion, so they never count.
    public bool ShouldCountPlay => Duration > TimeSpan.Zero;
}
public sealed class PlaybackFailedEventArgs(long playbackId, string sourcePath, Exception exception) : EventArgs
{
    public long PlaybackId { get; } = playbackId;
    public string SourcePath { get; } = sourcePath;
    public Exception Exception { get; } = exception;
}
public sealed record AudioOutputDevice(int Number, string Name);

/// <summary>Decodes audio locally with FFmpeg; NAudio owns the Windows output device.</summary>
public sealed class AudioPlayer : IDisposable
{
    private readonly object gate = new();
    private Session? active;
    private CancellationTokenSource? pendingStart;
    private long generation;
    private long playbackSequence;
    private long currentPlaybackId;
    private bool disposed;
    private float volume = .75f;
    private int outputDeviceNumber = -1;
    private string? source;
    private TimeSpan duration;
    private bool wantsPlayback;
    private TimeSpan pendingPosition;
    private TimeSpan seekListened;
    private Task seekCleanup = Task.CompletedTask;

    public event EventHandler? StateChanged;
    public event EventHandler? TrackEnded;
    public event EventHandler<PlaybackCompletedEventArgs>? PlaybackCompleted;
    public event EventHandler<Exception>? PlaybackFailed;
    public event EventHandler<PlaybackFailedEventArgs>? PlaybackFailedDetailed;
    public int OutputDeviceNumber { get { lock (gate) return outputDeviceNumber; } set { lock (gate) outputDeviceNumber = value; } }
    public static IReadOnlyList<AudioOutputDevice> GetOutputDevices()
    {
        var devices = new List<AudioOutputDevice> { new(-1, "Windows default output") };
        for (var i = 0; i < WaveOut.DeviceCount; i++) devices.Add(new(i, WaveOut.GetCapabilities(i).ProductName));
        return devices;
    }

    public bool IsPlaying
    {
        get
        {
            lock (gate)
                return active?.Output.PlaybackState == PlaybackState.Playing;
        }
    }
    public bool WantsPlayback { get { lock (gate) return currentPlaybackId != 0 && wantsPlayback; } }
    public long CurrentPlaybackId
    {
        get
        {
            lock (gate)
                return currentPlaybackId;
        }
    }
    public TimeSpan Duration
    {
        get
        {
            lock (gate)
                return duration;
        }
    }
    public TimeSpan Position
    {
        get
        {
            lock (gate)
            {
                if (active is not { } session)
                    return currentPlaybackId != 0 ? pendingPosition : TimeSpan.Zero;
                try
                {
                    return session.Offset + TimeSpan.FromSeconds((double)session.Output.GetPosition() / session.Provider.WaveFormat.AverageBytesPerSecond);
                }
                catch (ObjectDisposedException) { return session.Offset; }
            }
        }
    }
    public float Volume
    {
        get
        {
            lock (gate)
                return volume;
        }
        set
        {
            lock (gate)
            {
                volume = Math.Clamp(value, 0, 1);
                if (active is { } session)
                    session.Output.Volume = volume;
            }
        }
    }

    public async Task PlayAsync(string path, CancellationToken cancellationToken = default) => await PlayIdentifiedAsync(path, cancellationToken);

    /// <summary>Returns a stable identity for this playback, or zero if a newer request superseded it.</summary>
    public async Task<long> PlayIdentifiedAsync(string path, CancellationToken cancellationToken = default, TimeSpan? knownDuration = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Stop();
        long request;
        long playbackId;
        using var startCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (gate)
        {
            pendingStart = startCancellation;
            request = ++generation;
            playbackId = currentPlaybackId = ++playbackSequence;
            wantsPlayback = true; pendingPosition = TimeSpan.Zero; seekListened = TimeSpan.Zero; source = null; duration = TimeSpan.Zero;
        }
        try
        {
            var durationMs = knownDuration is { } known && known > TimeSpan.Zero
                ? known.TotalMilliseconds
                : (await AudioMetadata.ReadAsync(path, startCancellation.Token).ConfigureAwait(false)).DurationMs;
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (request != generation)
                    return 0;
                source = Path.GetFullPath(path);
                duration = TimeSpan.FromMilliseconds(durationMs);
            }
            await Task.Run(() => StartAsync(path, TimeSpan.Zero, request, playbackId, TimeSpan.Zero, startCancellation.Token), startCancellation.Token).ConfigureAwait(false);
            lock (gate)
                return currentPlaybackId == playbackId ? playbackId : 0;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && request != Volatile.Read(ref generation))
        {
            // A seek or tag write that took over this start carries on the same playback.
            lock (gate)
                return currentPlaybackId == playbackId ? playbackId : 0;
        }
        catch
        {
            lock (gate)
                if (request == generation)
                {
                    currentPlaybackId = 0; wantsPlayback = false;
                    generation++;
                }
            throw;
        }
        finally { lock (gate) if (ReferenceEquals(pendingStart, startCancellation)) pendingStart = null; }
    }

    private async Task StartAsync(string path, TimeSpan offset, long request, long playbackId, TimeSpan listenedBefore, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var process = MediaTools.Start("ffmpeg", new[] { "-hide_banner", "-nostdin", "-v", "error", "-ss", offset.TotalSeconds.ToString(CultureInfo.InvariantCulture), "-i", path,
            "-map", "0:a:0", "-vn", "-f", "s16le", "-acodec", "pcm_s16le", "-ar", "48000", "-ac", "2", "pipe:1" });
        var session = new Session(process, offset, Path.GetFullPath(path), playbackId, listenedBefore, OutputDeviceNumber);
        session.ErrorText = process.StandardError.ReadToEndAsync();
        using var cancelStartup = cancellationToken.Register(() => { session.Cancellation.Cancel(); MediaTools.Kill(process); });
        try
        {
            // Prefill 250 ms before starting the output, so a short pipe read cannot
            // immediately produce silence while the decoder catches up.
            var initial = new byte[48000];
            var count = 0;
            while (count < initial.Length)
            {
                var read = await process.StandardOutput.BaseStream.ReadAsync(initial.AsMemory(count), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                count += read;
            }
            if (count == 0)
            {
                await process.WaitForExitAsync(cancellationToken);
                throw new IOException("Audio decoding failed. The file may be unavailable, unsupported, or protected by DRM. " + await session.ErrorText);
            }
            if (offset > TimeSpan.Zero) FadeIn(initial, count);
            session.Provider.Buffer.AddSamples(initial, 0, count);
            session.Output.Init(session.Provider);
            var accepted = false;
            lock (gate)
            {
                if (!disposed && request == generation)
                {
                    session.Output.Volume = volume;
                    session.Output.PlaybackStopped += (_, args) => OnPlaybackStopped(session, request, args.Exception);
                    active = session; pendingPosition = offset; accepted = true;
                    if (wantsPlayback) session.Output.Play();
                }
            }
            if (!accepted) { session.Dispose(); return; }
            session.Pump = PumpAsync(session, request);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            lock (gate)
                if (ReferenceEquals(active, session))
                {
                    active = null;
                    currentPlaybackId = 0;
                }
            session.Dispose();
            throw;
        }
    }

    private async Task PumpAsync(Session session, long request)
    {
        try
        {
            var buffer = new byte[32768];
            while (true)
            {
                var count = await session.Process.StandardOutput.BaseStream.ReadAsync(buffer, session.Cancellation.Token);
                if (count == 0)
                    break;
                while (session.Provider.Buffer.BufferLength - session.Provider.Buffer.BufferedBytes < count)
                    await Task.Delay(15, session.Cancellation.Token);
                session.Provider.Buffer.AddSamples(buffer, 0, count);
            }
            await session.Process.WaitForExitAsync(session.Cancellation.Token);
            if (session.Process.ExitCode != 0)
                throw new IOException("Audio decoding stopped unexpectedly. " + await session.ErrorText);
            session.Provider.Completed = true;
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) when (session.Cancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            bool current;
            lock (gate)
            {
                current = request == generation && ReferenceEquals(active, session);
                if (current)
                {
                    active = null;
                    currentPlaybackId = 0; wantsPlayback = false;
                    generation++;
                }
            }
            session.Dispose();
            if (current)
            {
                RaisePlaybackFailed(session.PlaybackId, session.SourcePath, error);
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private void OnPlaybackStopped(Session session, long request, Exception? error)
    {
        bool ended;
        PlaybackCompletedEventArgs? completion = null;
        lock (gate)
        {
            if (request != generation || !ReferenceEquals(active, session) || session.Cancellation.IsCancellationRequested)
                return;
            ended = error is null && session.Provider.Completed && session.Provider.Buffer.BufferedBytes == 0;
            if (ended)
            {
                completion = new PlaybackCompletedEventArgs(session.SourcePath, session.PlaybackId, session.ListenedBefore + Heard(session), duration);
                pendingPosition = duration;
            }
            else
                currentPlaybackId = 0;
            active = null; wantsPlayback = false;
            generation++;
        }
        // Dispose on another thread: disposing WaveOut from its callback can deadlock.
        _ = Task.Run(session.Dispose);
        if (error is not null)
            RaisePlaybackFailed(session.PlaybackId, session.SourcePath, error);
        else if (ended)
        {
            PlaybackCompleted?.Invoke(this, completion!);
            TrackEnded?.Invoke(this, EventArgs.Empty);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Pause()
    {
        lock (gate)
        {
            wantsPlayback = false;
            active?.Output.Pause();
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
    public void Resume()
    {
        lock (gate)
        {
            if (currentPlaybackId != 0) wantsPlayback = true;
            active?.Output.Play();
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Seek(TimeSpan position)
    {
        string? path;
        long request;
        Session? previous;
        CancellationTokenSource? previousStart;
        var startCancellation = new CancellationTokenSource();
        long playbackId;
        TimeSpan listenedBefore;
        Task cleanup;
        lock (gate)
        {
            if (currentPlaybackId == 0 || source is null) { startCancellation.Dispose(); return; }
            previousStart = pendingStart; pendingStart = startCancellation;
            position = TimeSpan.FromMilliseconds(Math.Clamp(position.TotalMilliseconds, 0, Math.Max(0, duration.TotalMilliseconds - 1)));
            path = source; previous = active; playbackId = currentPlaybackId;
            listenedBefore = previous == null ? seekListened : previous.ListenedBefore + Heard(previous);
            seekListened = listenedBefore; pendingPosition = position; active = null; request = ++generation;
            if (previous != null) seekCleanup = Task.Run(previous.Dispose);
            cleanup = seekCleanup;
        }
        CancelInBackground(previousStart);
        _ = Task.Run(() => SeekAsync(path, position, request, playbackId, listenedBefore, startCancellation, cleanup));
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Runs <paramref name="change"/> (a tag write, rename or move) with <paramref name="path"/> closed if it is the playing file,
    /// then reopens it where it left off, paused if it was paused. <paramref name="change"/> returns the file's new path when it moved it.
    /// Blocks until the change is done, so call it off the UI thread.
    /// </summary>
    public void ReleaseSourceWhile(string path, Func<string?> change)
    {
        if (string.IsNullOrWhiteSpace(path)) { change(); return; }
        var full = Path.GetFullPath(path);
        Session? previous = null;
        CancellationTokenSource? previousStart = null;
        long request = 0, playbackId;
        TimeSpan position = TimeSpan.Zero, listenedBefore = TimeSpan.Zero;
        var earlier = Task.CompletedTask;
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool open;
        lock (gate)
        {
            playbackId = currentPlaybackId;
            open = playbackId != 0 && string.Equals(source, full, StringComparison.OrdinalIgnoreCase) && (active != null || pendingStart != null);
            if (open)
            {
                previous = active; previousStart = pendingStart; pendingStart = null;
                position = previous == null ? pendingPosition : previous.Offset + Heard(previous);
                listenedBefore = previous == null ? seekListened : previous.ListenedBefore + Heard(previous);
                seekListened = listenedBefore; pendingPosition = position; active = null; request = ++generation;
                // A seek made during the change waits for it, as it would for a previous seek's cleanup.
                earlier = seekCleanup; seekCleanup = released.Task;
            }
        }
        if (!open)
        {
            // Nothing has the file open; a finished track only needs to follow a move.
            Follow(change(), full, playbackId);
            return;
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            // Cancelled here rather than in the background, so a starting decoder has exited before the file is touched.
            try { previousStart?.Cancel(); } catch (ObjectDisposedException) { }
            earlier.Wait();
            previous?.Dispose();
            Follow(change(), full, playbackId);
        }
        finally
        {
            released.SetResult();
            CancellationTokenSource? startCancellation = null;
            lock (gate)
                if (request == generation && !disposed)
                {
                    startCancellation = new CancellationTokenSource();
                    pendingStart = startCancellation; path = source ?? full;
                }
            // A seek, Stop or new track during the change has already replaced this playback.
            if (startCancellation != null)
                _ = Task.Run(() => SeekAsync(path, position, request, playbackId, listenedBefore, startCancellation, Task.CompletedTask));
        }
    }

    private void Follow(string? moved, string full, long playbackId)
    {
        if (moved == null) return;
        lock (gate)
            if (currentPlaybackId == playbackId && string.Equals(source, full, StringComparison.OrdinalIgnoreCase))
                source = Path.GetFullPath(moved);
    }

    private async Task SeekAsync(string path, TimeSpan position, long request, long playbackId, TimeSpan listenedBefore, CancellationTokenSource startCancellation, Task cleanup)
    {
        try { await cleanup.ConfigureAwait(false); lock (gate) if (request == generation && source != null) path = source; await StartAsync(path, position, request, playbackId, listenedBefore, startCancellation.Token).ConfigureAwait(false); }
        catch (Exception error)
        {
            lock (gate)
            {
                if (request != generation) return;
                currentPlaybackId = 0; wantsPlayback = false;
            }
            RaisePlaybackFailed(playbackId, path, error);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            lock (gate) if (ReferenceEquals(pendingStart, startCancellation)) pendingStart = null;
            startCancellation.Dispose();
        }
    }

    private static void CancelInBackground(CancellationTokenSource? cancellation)
    {
        if (cancellation == null) return;
        _ = Task.Run(() => { try { cancellation.Cancel(); } catch (ObjectDisposedException) { } });
    }

    public void Stop()
    {
        Session? session;
        CancellationTokenSource? pending;
        lock (gate)
        {
            session = active; pending = pendingStart; pendingStart = null;
            active = null;
            currentPlaybackId = 0; wantsPlayback = false; pendingPosition = TimeSpan.Zero;
            generation++;
        }
        CancelInBackground(pending);
        if (session != null) _ = Task.Run(session.Dispose);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
        }
        Stop();
        GC.SuppressFinalize(this);
    }

    // Fade the first 5 ms of a seek to avoid a discontinuity at the new position.
    private static void FadeIn(byte[] samples, int count)
    {
        const int frames = 240;
        for (var frame = 0; frame < frames && frame * 4 + 3 < count; frame++)
            for (var channel = 0; channel < 2; channel++)
            {
                var index = frame * 4 + channel * 2;
                var sample = (short)(samples[index] | (samples[index + 1] << 8));
                var faded = (short)(sample * frame / frames);
                samples[index] = (byte)faded; samples[index + 1] = (byte)(faded >> 8);
            }
    }

    private sealed class FiniteProvider : IWaveProvider
    {
        public BufferedWaveProvider Buffer { get; } = new(new WaveFormat(48000, 16, 2)) { BufferDuration = TimeSpan.FromSeconds(4), ReadFully = true };
        public volatile bool Completed;
        public WaveFormat WaveFormat => Buffer.WaveFormat;
        public int Read(byte[] buffer, int offset, int count)
        {
            if (Completed)
            {
                var available = Buffer.BufferedBytes;
                if (available == 0)
                    return 0;
                count = Math.Min(count, available);
            }
            return Buffer.Read(buffer, offset, count);
        }
    }

    private static TimeSpan Heard(Session session)
    {
        try
        {
            return TimeSpan.FromSeconds((double)session.Output.GetPosition() / session.Provider.WaveFormat.AverageBytesPerSecond);
        }
        catch (ObjectDisposedException) { return TimeSpan.Zero; }
    }

    private void RaisePlaybackFailed(long playbackId, string sourcePath, Exception error)
    {
        PlaybackFailed?.Invoke(this, error);
        PlaybackFailedDetailed?.Invoke(this, new PlaybackFailedEventArgs(playbackId, sourcePath, error));
    }

    private sealed class Session(Process process, TimeSpan offset, string sourcePath, long playbackId, TimeSpan listenedBefore, int outputDeviceNumber) : IDisposable
    {
        public Process Process { get; } = process;
        public TimeSpan Offset { get; } = offset;
        public string SourcePath { get; } = sourcePath;
        public long PlaybackId { get; } = playbackId;
        public TimeSpan ListenedBefore { get; } = listenedBefore;
        public FiniteProvider Provider { get; } = new();
        public WaveOutEvent Output { get; } = new() { DesiredLatency = 120, DeviceNumber = outputDeviceNumber };
        public CancellationTokenSource Cancellation { get; } = new();
        public Task<string> ErrorText { get; set; } = Task.FromResult("");
        public Task? Pump
        {
            get; set;
        }
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;
            Cancellation.Cancel();
            MediaTools.Kill(Process);
            Output.Stop();
            Output.Dispose();
            Process.Dispose();
            // Keep CTS alive until the asynchronous pump has observed cancellation.
        }
    }
}
