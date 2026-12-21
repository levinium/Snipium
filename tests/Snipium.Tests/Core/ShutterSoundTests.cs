using System.Buffers.Binary;
using Snipium.Core.Platform;
using Snipium.Core.Storage;

namespace Snipium.Tests.Core;

public class ShutterSoundTests
{
    [Fact]
    public void Embedded_sound_is_a_short_16_bit_mono_wav()
    {
        var wav = ShutterSound.Wav;

        Assert.True(wav.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.True(wav.AsSpan(8, 4).SequenceEqual("WAVE"u8));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20)));      // PCM
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22)));      // mono
        Assert.Equal(44100, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(16, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34)));
        var ms = (wav.Length - 44) / 2 * 1000 / 44100;
        Assert.InRange(ms, 250, 500);
    }

    [Fact]
    public void File_copy_is_written_once_into_the_app_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "snipium-test-" + Guid.NewGuid().ToString("N"));
        var previous = AppPaths.RootOverride;
        AppPaths.RootOverride = root;
        try
        {
            var path = ShutterSound.FilePath();

            Assert.Equal(Path.Combine(root, "shutter.wav"), path);
            Assert.Equal(ShutterSound.Wav, File.ReadAllBytes(path!));
            var written = File.GetLastWriteTimeUtc(path!);
            Assert.Equal(path, ShutterSound.FilePath());
            Assert.Equal(written, File.GetLastWriteTimeUtc(path!));
        }
        finally
        {
            AppPaths.RootOverride = previous;
            Directory.Delete(root, recursive: true);
        }
    }
}
