using NAudio.Wave;

namespace CcxShell.Core;

/// <summary>
/// The default microphone as 16 kHz mono samples, which is what the model takes; Windows
/// converts from the microphone's own format. Held in memory only: what you say is never
/// written to disk.
/// </summary>
public sealed class VoiceRecorder : IDisposable
{
    public const int Rate = 16000;

    private readonly object _lock = new();
    private List<float> _samples = [];
    private WaveIn? _mic;
    private float _peak;

    public static bool HasMicrophone
    {
        get
        {
            try { return WaveIn.DeviceCount > 0; }
            catch (Exception) { return false; }
        }
    }

    /// <summary>Opens the microphone. Throws when there is none or Windows refuses it.</summary>
    public void Start()
    {
        Stop();
        lock (_lock)
        {
            _samples = new List<float>(Rate * 30);
            _peak = 0;
        }
        var mic = new WaveIn { DeviceNumber = -1, WaveFormat = new WaveFormat(Rate, 16, 1), BufferMilliseconds = 50 };
        mic.DataAvailable += (_, e) =>
        {
            lock (_lock)
                for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
                {
                    float sample = BitConverter.ToInt16(e.Buffer, i) / 32768f;
                    _samples.Add(sample);
                    float loud = Math.Abs(sample);
                    if (loud > _peak) _peak = loud;
                }
        };
        try { mic.StartRecording(); }
        catch
        {
            mic.Dispose();
            throw;
        }
        _mic = mic;
    }

    /// <summary>Samples heard in this take so far.</summary>
    public int Count { get { lock (_lock) return _samples.Count; } }

    /// <summary>
    /// The phrase that starts at that sample: all of it once you have paused after it
    /// (Whole), and until then only its newest part, at most this long. Looked for in place,
    /// so a long phrase is not copied again on every look.
    /// </summary>
    public (float[] Samples, bool Whole) Phrase(int start, int newest)
    {
        lock (_lock)
        {
            var said = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_samples);
            said = said[Math.Min(start, said.Length)..];
            int end = VoiceFlow.PhraseEnd(said, Rate);
            return end > 0 ? (said[..Math.Min(end, said.Length)].ToArray(), true)
                           : (said[Math.Max(0, said.Length - newest)..].ToArray(), false);
        }
    }

    /// <summary>The newest samples, ending now; silence in front when there are not that many yet.</summary>
    public void Latest(Span<float> into)
    {
        lock (_lock)
        {
            var all = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_samples);
            int take = Math.Min(into.Length, all.Length);
            into[..^take].Clear();
            all[^take..].CopyTo(into[^take..]);
        }
    }

    /// <summary>Closes the microphone and hands over what it heard, with the loudest sample (0..1).</summary>
    public (float[] Samples, float Peak) Stop()
    {
        if (_mic is { } mic)
        {
            _mic = null;
            try { mic.StopRecording(); }
            catch (Exception) { /* already gone */ }
            mic.Dispose();
        }
        lock (_lock)
        {
            var take = (_samples.ToArray(), _peak);
            _samples = [];
            _peak = 0;
            return take;
        }
    }

    public void Dispose() => Stop();
}
