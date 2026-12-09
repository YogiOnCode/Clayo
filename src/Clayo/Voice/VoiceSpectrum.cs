namespace CcxShell.Core;

/// <summary>
/// How loud the microphone is in a few bands of the voice's range, for the island's bars
/// (VoiceBars). One band is one tone measured over the last few milliseconds (Goertzel), which
/// for a dozen bands costs far less than a full transform and needs no library.
/// </summary>
public static class VoiceSpectrum
{
    /// <summary>Samples looked at: 32 ms at 16 kHz, short enough for the bars to follow syllables.</summary>
    public const int Window = 512;

    // Where a voice is: below 150 Hz is mostly hum, above 4 kHz mostly hiss.
    private const double LowHz = 150, HighHz = 4000;

    // A band this quiet shows nothing; this loud, a full bar. A room's noise sits near the floor,
    // speech into a laptop microphone near the top.
    private const double FloorDb = -58, FullDb = -22;

    /// <summary>Fills each band with 0..1, the lowest tone first. Fewer samples than Window is fine.</summary>
    public static void Bands(ReadOnlySpan<float> samples, Span<float> bands)
    {
        int n = samples.Length;
        if (n < 2)
        {
            bands.Clear();
            return;
        }

        // Faded in and out (Hann), or a tone between two bands would leak into all of them.
        Span<double> shaped = n <= Window ? stackalloc double[n] : new double[n];
        for (int i = 0; i < n; i++)
            shaped[i] = samples[i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1)));

        for (int b = 0; b < bands.Length; b++)
        {
            double hz = LowHz * Math.Pow(HighHz / LowHz, bands.Length == 1 ? 0 : (double)b / (bands.Length - 1));
            double coeff = 2 * Math.Cos(2 * Math.PI * hz / VoiceRecorder.Rate), s1 = 0, s2 = 0;
            foreach (double x in shaped)
            {
                double s = x + coeff * s1 - s2;
                s2 = s1;
                s1 = s;
            }
            // A full-scale tone on the band comes out as 1 (0 dB): the fade halves what a tone sums to.
            double tone = 4 * Math.Sqrt(Math.Max(0, s1 * s1 + s2 * s2 - coeff * s1 * s2)) / n;
            double db = 20 * Math.Log10(Math.Max(tone, 1e-9));
            bands[b] = (float)Math.Clamp((db - FloorDb) / (FullDb - FloorDb), 0, 1);
        }
    }
}
