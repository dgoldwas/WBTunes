namespace WBTunes.Core;

/// <summary>Estimates the time left in a library XML export from how fast each kind of work is going in this export, leaning on the rates
/// the last export measured until enough of this one has been seen. Without either, the time left for that work is unknown.</summary>
public sealed class XmlExportEstimate
{
    /// <summary>Seconds per track, per smart playlist and per plain playlist; negative where unknown.</summary>
    readonly double[] previous = { -1, -1, -1 };
    // How much of each kind of work has to be seen before this export's own rate is trusted over the last export's.
    static readonly long[] Trusted = { 5000, 3, 50 };
    double shownFraction;

    public XmlExportEstimate(double[]? previousRates)
    {
        if (previousRates is { Length: 3 }) for (var i = 0; i < 3; i++) previous[i] = double.IsFinite(previousRates[i]) && previousRates[i] >= 0 ? previousRates[i] : -1;
    }

    public XmlExportProgress Progress { get; private set; }

    public void Update(XmlExportProgress progress) => Progress = progress;

    double Rate(int kind, long done, TimeSpan time)
    {
        var live = done > 0 ? time.TotalSeconds / done : -1;
        if (previous[kind] < 0) return live;
        if (live < 0) return previous[kind];
        var weight = Math.Min(1.0, (double)done / Trusted[kind]);
        return weight * live + (1 - weight) * previous[kind];
    }

    /// <summary>The time the export still needs, or null until it can be estimated.</summary>
    public TimeSpan? Remaining
    {
        get
        {
            var p = Progress;
            if (p.Stage == XmlExportStage.Starting) return null;
            if (p.Stage is XmlExportStage.Saving or XmlExportStage.Finished) return TimeSpan.Zero;
            double seconds = 0;
            foreach (var (kind, done, total, time) in new[] { (0, p.TracksWritten, p.TrackCount, p.TrackTime), (1, (long)p.SmartPlaylistsWritten, (long)p.SmartPlaylistCount, p.SmartPlaylistTime), (2, (long)p.PlainPlaylistsWritten, (long)p.PlainPlaylistCount, p.PlainPlaylistTime) })
            {
                if (total <= done) continue;
                var rate = Rate(kind, done, time);
                if (rate < 0) return null;
                seconds += (total - done) * rate;
            }
            return TimeSpan.FromSeconds(seconds);
        }
    }

    /// <summary>How much of the export's time has passed, from 0 to 1, or null until it can be estimated. It never goes backward,
    /// even when the estimate of what is left grows.</summary>
    public double? Fraction
    {
        get
        {
            if (Remaining is not { } remaining) return null;
            var p = Progress; var elapsed = (p.TrackTime + p.SmartPlaylistTime + p.PlainPlaylistTime).TotalSeconds;
            var fraction = elapsed + remaining.TotalSeconds <= 0 ? 1 : elapsed / (elapsed + remaining.TotalSeconds);
            return shownFraction = Math.Max(shownFraction, Math.Clamp(fraction, 0, 1));
        }
    }

    /// <summary>The rates to remember for the next export: this export's where it did that kind of work, otherwise the last export's.</summary>
    public double[] Rates
    {
        get
        {
            var p = Progress;
            double Measured(int kind, long done, TimeSpan time) => done > 0 ? time.TotalSeconds / done : previous[kind];
            return new[] { Measured(0, p.TracksWritten, p.TrackTime), Measured(1, p.SmartPlaylistsWritten, p.SmartPlaylistTime), Measured(2, p.PlainPlaylistsWritten, p.PlainPlaylistTime) };
        }
    }

    /// <summary>A short line for the progress toast, such as "Playlists 37 of 112 · about 2 min left".</summary>
    public string Describe()
    {
        var p = Progress;
        var step = p.Stage switch
        {
            XmlExportStage.Tracks => $"Songs {p.TracksWritten:N0} of {p.TrackCount:N0}",
            XmlExportStage.Playlists => $"Playlists {p.PlaylistsWritten:N0} of {p.PlaylistCount:N0}",
            XmlExportStage.Saving => "Saving file",
            XmlExportStage.Finished => "Finishing",
            _ => "Starting",
        };
        return Remaining is { } left && p.Stage is not (XmlExportStage.Saving or XmlExportStage.Finished) ? $"{step} · {DescribeRemaining(left)}" : step + "…";
    }

    public static string DescribeRemaining(TimeSpan left)
    {
        var seconds = left.TotalSeconds;
        if (seconds < 10) return "a few seconds left";
        if (seconds < 60) return $"about {Math.Ceiling(seconds / 5) * 5:0} sec left";
        var minutes = (int)Math.Round(seconds / 60);
        return minutes < 60 ? $"about {minutes} min left" : $"about {minutes / 60} hr {minutes % 60} min left";
    }
}
