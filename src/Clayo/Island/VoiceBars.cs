using System.Windows;
using System.Windows.Media;

namespace CcxShell.UI;

/// <summary>
/// The island's bars while the microphone is open: they rise with your voice and settle to
/// dots when you pause, so you can see that you are heard. The lowest tones are in the middle
/// and the higher ones mirrored to both sides, which keeps the shape steady instead of leaning
/// to one end. While the text is being made they ripple instead.
/// </summary>
public sealed class VoiceBars : FrameworkElement
{
    /// <summary>Bands to ask VoiceInput.Spectrum for: the middle bar and one per side step.</summary>
    public const int Bands = 7;

    private const int Count = 2 * Bands - 1;
    private const double Gap = 3, Least = 3;

    private static readonly Color Top = Color.FromRgb(0xFF, 0xBA, 0x8C), Bottom = Color.FromRgb(0xD2, 0x75, 0x56);

    private readonly double[] _shown = new double[Count];
    private double _ripple;
    private Brush? _fill;
    private double _fillHeight;

    /// <summary>One frame: what was heard per band (0..1, lowest first), or the ripple while writing.</summary>
    public void Show(ReadOnlySpan<float> heard, bool writing)
    {
        _ripple += 0.37;
        for (int i = 0; i < Count; i++)
        {
            int band = Math.Abs(i - (Bands - 1));
            double want = writing ? 0.16 + 0.14 * Math.Sin(_ripple - i * 0.7)
                        : band < heard.Length ? heard[band] : 0;
            // Up fast, down slowly: a bar that drops as fast as the voice does only flickers.
            _shown[i] += (want - _shown[i]) * (want > _shown[i] ? 0.55 : 0.22);
        }
        InvalidateVisual();
    }

    /// <summary>Back to dots, for the next time the island listens.</summary>
    public void Clear()
    {
        Array.Clear(_shown);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        // One gradient over the whole height, so a short bar is the colour of a tall one's middle.
        if (_fill is null || _fillHeight != h)
        {
            _fill = new LinearGradientBrush(Top, Bottom, new Point(0, 0), new Point(0, h))
            {
                MappingMode = BrushMappingMode.Absolute,
            };
            _fill.Freeze();
            _fillHeight = h;
        }
        var fill = _fill;

        double bar = (w - Gap * (Count - 1)) / Count;
        for (int i = 0; i < Count; i++)
        {
            double tall = Math.Max(Least, _shown[i] * h), r = Math.Min(bar, tall) / 2;
            dc.PushOpacity(0.55 + 0.45 * Math.Min(1, _shown[i] * 1.6));
            dc.DrawRoundedRectangle(fill, null, new Rect(i * (bar + Gap), (h - tall) / 2, bar, tall), r, r);
            dc.Pop();
        }
    }
}
