using System.IO;
using SherpaOnnx;

namespace CcxShell.Core;

/// <summary>The Accurate model (VoiceModel.Accurate), through sherpa-onnx.</summary>
internal sealed class AccurateEngine : IVoiceEngine
{
    private readonly OfflineRecognizer _recognizer;

    public AccurateEngine(string dir, int threads)
    {
        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = VoiceRecorder.Rate;
        config.ModelConfig.Transducer.Encoder = Path.Combine(dir, "encoder.int8.onnx");
        config.ModelConfig.Transducer.Decoder = Path.Combine(dir, "decoder.int8.onnx");
        config.ModelConfig.Transducer.Joiner = Path.Combine(dir, "joiner.int8.onnx");
        config.ModelConfig.Tokens = Path.Combine(dir, "tokens.txt");
        config.ModelConfig.ModelType = "nemo_transducer";
        config.ModelConfig.NumThreads = threads;
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.Debug = 0;
        config.DecodingMethod = "greedy_search";

        _recognizer = new OfflineRecognizer(config);
        // The first decode sets up buffers inside onnxruntime; done here it is not felt later.
        Decode(new float[VoiceRecorder.Rate]);
    }

    public string Decode(float[] samples)
    {
        using var stream = _recognizer.CreateStream();
        stream.AcceptWaveform(VoiceRecorder.Rate, samples);
        _recognizer.Decode(stream);
        return stream.Result.Text;
    }

    public void Dispose() => _recognizer.Dispose();
}
