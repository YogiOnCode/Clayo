namespace CcxShell.Core;

/// <summary>A loaded speech model. One take at a time.</summary>
internal interface IVoiceEngine : IDisposable
{
    string Decode(float[] samples);
}

/// <summary>
/// Speech to text on this PC, with nothing sent anywhere, by the model you picked, on the CPU. A
/// model takes memory, so it is loaded at the first take and let go again once voice has not been
/// used for a while.
/// </summary>
public sealed class VoiceTranscriber : IDisposable
{
    /// <summary>Unused this long, the model leaves memory. The next take loads it again.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(10);

    private readonly object _gate = new();
    private readonly Timer _idle;
    private IVoiceEngine? _engine;
    private DateTime _usedAt;
    private bool _disposed;

    public VoiceTranscriber(VoiceChoice model)
    {
        Model = model;
        _idle = new Timer(_ => LetGo(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public VoiceChoice Model { get; private set; }

    public bool Loaded { get { lock (_gate) return _engine is not null; } }

    /// <summary>
    /// Loads the model ahead of the first take, while you are still speaking. Failures wait
    /// for Transcribe to report them.
    /// </summary>
    public void Warm() => Task.Run(() =>
    {
        try { lock (_gate) Ready(); }
        catch (Exception) { }
    });

    /// <summary>The text of a take, on a background thread. One at a time.</summary>
    public Task<string> Transcribe(float[] samples) => Task.Run(() =>
    {
        lock (_gate)
        {
            try
            {
                var text = Ready().Decode(samples);
                _usedAt = DateTime.UtcNow;
                return text;
            }
            catch (VoiceModelException)
            {
                // Its process is gone: the next take starts it again.
                Drop();
                throw;
            }
        }
    });

    private IVoiceEngine Ready()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_engine is { } loaded) return loaded;

        int threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        var dir = Model.Pack.Dir;
        using var verified = VoiceModel.Verify(dir, Model.Pack.Files);
        _engine = Model.Language is { } language
            ? new CompactEngine(dir, Model.Pack, language, threads)
            : new AccurateEngine(dir, threads);
        _usedAt = DateTime.UtcNow;
        return _engine;
    }

    private void Drop()
    {
        _engine?.Dispose();
        _engine = null;
    }

    private void LetGo()
    {
        // Not while a take is being decoded: the timer would only wait behind it.
        if (!Monitor.TryEnter(_gate)) return;
        try
        {
            if (_engine is null || DateTime.UtcNow - _usedAt < KeepFor) return;
            Drop();
        }
        finally { Monitor.Exit(_gate); }
    }

    /// <summary>Lets the model go now: its files are about to be removed.</summary>
    public void Unload()
    {
        lock (_gate) Drop();
    }

    /// <summary>Another model or language from the next take on.</summary>
    public void Use(VoiceChoice model)
    {
        lock (_gate)
        {
            Drop();
            Model = model;
        }
    }

    public void Dispose()
    {
        _idle.Dispose();
        lock (_gate)
        {
            _disposed = true;
            Drop();
        }
    }
}
