using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace CcxShell.Core;

/// <summary>
/// The Compact model in clayo-tinyasr.exe (native/tinyasr), a process of its own: TinyASR ends
/// its process on an internal error, and that must not be Clayo with your sessions in it. It gets
/// the model and the recordings through a pipe and ends when the pipe closes.
/// </summary>
internal sealed class CompactEngine : IVoiceEngine
{
    public static string Exe => Path.Combine(AppContext.BaseDirectory, "clayo-tinyasr.exe");

    /// <summary>In every release; missing only from a build made without Rust.</summary>
    public static bool Available => File.Exists(Exe);

    /// <summary>A take is two minutes at most and takes seconds: after this long it hangs.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);

    private readonly Process _process;
    private readonly Stream _to;
    private readonly Stream _from;

    /// <summary>The caller holds the files verified meanwhile (VoiceModel.Verify).</summary>
    public CompactEngine(string dir, VoicePack pack, string language, int threads)
    {
        _process = Process.Start(new ProcessStartInfo(Exe, [language, threads.ToString()])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        })!;
        _to = _process.StandardInput.BaseStream;
        _from = _process.StandardOutput.BaseStream;
        try
        {
            Ask(() =>
            {
                // Unpacked on the way: no unpacked copy on disk that would have to be checked too.
                foreach (var file in pack.Files) SendUnpacked(Path.Combine(dir, file.Name));
                return Receive();
            });
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public string Decode(float[] samples) => Ask(() =>
    {
        Send(MemoryMarshal.AsBytes<float>(samples));
        return System.Text.Encoding.UTF8.GetString(Receive());
    });

    private T Ask<T>(Func<T> exchange)
    {
        // Killed, it closes the pipe, and the read below ends.
        using var late = new Timer(_ => Kill(), null, Patience, Timeout.InfiniteTimeSpan);
        try { return exchange(); }
        catch (IOException e) { throw new VoiceModelException("the speech model stopped. Try again", e); }
    }

    private void Send(ReadOnlySpan<byte> bytes)
    {
        _to.Write(BitConverter.GetBytes(bytes.Length));
        _to.Write(bytes);
        _to.Flush();
    }

    private void SendUnpacked(string path)
    {
        using var file = File.OpenRead(path);
        // A .gz ends with its unpacked length.
        var length = new byte[4];
        file.Seek(-4, SeekOrigin.End);
        file.ReadExactly(length);
        file.Position = 0;
        _to.Write(length);
        using var unpacked = new GZipStream(file, CompressionMode.Decompress);
        unpacked.CopyTo(_to);
        _to.Flush();
    }

    private byte[] Receive()
    {
        var length = new byte[4];
        _from.ReadExactly(length);
        var bytes = new byte[BitConverter.ToInt32(length)];
        _from.ReadExactly(bytes);
        return bytes;
    }

    private void Kill()
    {
        try { _process.Kill(); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        // Waited for: an update swaps the folder its exe is in right after Clayo quits.
        Kill();
        _process.WaitForExit(2000);
        _process.Dispose();
    }
}
