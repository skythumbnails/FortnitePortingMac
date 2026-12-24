using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using CUE4Parse_Conversion.Sounds;
using CUE4Parse.GameTypes.FN.Assets.Exports.Sound;
using CUE4Parse.UE4.Assets.Exports.Sound;
using CUE4Parse.UE4.Assets.Exports.Sound.Node;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.Utils;
using FortnitePorting.CUE4Parse.Extensions;
using FortnitePorting.Shared.Extensions;
using Log = Serilog.Log;

namespace FortnitePorting.Exporting.Extensions;

public static class SoundExtensions
{
    private const int DecoderTimeout = 30000;
    
    public static bool TrySaveSoundToPath(USoundWave soundWave, string path,
        FileInfo? binkaDecoder = null, FileInfo? radaDecoder = null, FileInfo? vgmStream = null)
    {
        soundWave.Decode(true, out var format, out var data);
        if (data is null) soundWave.Decode(false, out format, out data);
        if (data is null) return false;

        switch (format.ToLower())
        {
            case "adpcm":
                return SaveADPCMAsWav(data, path, vgmStream);
            case "binka":
                return SaveBinkaAsWav(data, path, binkaDecoder);
            case "rada":
                return SaveRadaAsWav(data, path, radaDecoder);
            default:
                Log.Error("Sound {Name} is in the format {Format}, which has no decoder", soundWave.Name, format);
                return false;
        }
    }

    public static bool TrySaveSoundToPath(USoundWave soundWave, string path, out Stream stream,
        FileInfo? binkaDecoder = null, FileInfo? radaDecoder = null, FileInfo? vgmStream = null)
    {
        if (File.Exists(path) || TrySaveSoundToPath(soundWave, path, binkaDecoder, radaDecoder, vgmStream))
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read);
            return true;
        }

        stream = null;
        return false;
    }

    public static bool TrySaveSoundToAssets(USoundWave soundWave, string assetsRoot, out string path,
        FileInfo? binkaDecoder = null, FileInfo? radaDecoder = null, FileInfo? vgmStream = null)
    {
        path = Path.Combine(assetsRoot, soundWave.GetCleanedExportPath() + ".wav");
        Directory.CreateDirectory(path.SubstringBeforeLast("/"));

        if (File.Exists(path) || TrySaveSoundToPath(soundWave, path, binkaDecoder, radaDecoder, vgmStream))
        {
            return true;
        }

        return false;
    }

    public static bool TrySaveSoundToAssets(USoundWave soundWave, string assetsRoot, out Stream stream,
        FileInfo? binkaDecoder = null, FileInfo? radaDecoder = null, FileInfo? vgmStream = null)
    {
        var path = Path.Combine(assetsRoot, soundWave.GetCleanedExportPath() + ".wav");
        Directory.CreateDirectory(path.SubstringBeforeLast("/"));

        if (File.Exists(path) || TrySaveSoundToPath(soundWave, path, binkaDecoder, radaDecoder, vgmStream))
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read);
            return true;
        }

        stream = null;
        return false;
    }

    // True only when the decoder wrote a sound. Nothing it left behind survives a failure: the callers take an
    // existing file for a finished one.
    private static bool RunDecoderProcess(byte[] data, string outPath, string extension, FileInfo? decoder, string argumentsFormat)
    {
        decoder?.Refresh();
        if (decoder is not { Exists: true })
        {
            Log.Error("The {Extension} sound decoder is missing: {Decoder}", extension, decoder?.FullName);
            return false;
        }

        var tempPath = Path.ChangeExtension(outPath, extension);
        var succeeded = false;
        try
        {
            File.WriteAllBytes(tempPath, data);
            FileSystemExtensions.TryDeleteFile(outPath);

            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = decoder.FullName,
                Arguments = string.Format(argumentsFormat, tempPath, outPath),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            process.Start();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(DecoderTimeout))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                Log.Error("Decoding {Path} took longer than {Seconds} seconds", outPath, DecoderTimeout / 1000);
                return false;
            }

            succeeded = process.ExitCode == 0 && new FileInfo(outPath) is { Exists: true, Length: > 44 };
            if (!succeeded)
                Log.Error("Failed to decode {Path} (exit code {Code}): {Message}", outPath, process.ExitCode, $"{error.Result} {output.Result}".Trim());

            return succeeded;
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Failed to run the {Extension} sound decoder", extension);
            return false;
        }
        finally
        {
            FileSystemExtensions.TryDeleteFile(tempPath);
            if (!succeeded) FileSystemExtensions.TryDeleteFile(outPath);
        }
    }

    public static bool SaveBinkaAsWav(byte[] data, string outPath, FileInfo? binkaDecoder = null)
        => RunDecoderProcess(data, outPath, "binka", binkaDecoder, "-i \"{0}\" -o \"{1}\"");

    public static bool SaveRadaAsWav(byte[] data, string outPath, FileInfo? radaDecoder = null)
        => RunDecoderProcess(data, outPath, "rada", radaDecoder, "-i \"{0}\" -o \"{1}\"");

    public static bool SaveADPCMAsWav(byte[] data, string outPath, FileInfo? vgmStream = null)
        => RunDecoderProcess(data, outPath, "adpcm", vgmStream, "-o \"{1}\" \"{0}\"");

    extension(USoundCue root)
    {
        public List<Sound> HandleSoundTree(float offsetTime = 0.0f)
        {
            return root.FirstNode is null ? [] : HandleSoundTree(root.FirstNode.Load<USoundNode>(), offsetTime);
        }
    }

    extension(USoundNode? node)
    {
        public List<Sound> HandleSoundTree(float offsetTime = 0.0f)
        {
            var sounds = new List<Sound>();
            switch (node)
            {
                case USoundNodeWavePlayer player:
                {
                    sounds.Add(CreateSound(player, offsetTime));
                    break;
                }
                case USoundNodeDelay delay:
                {
                    foreach (var nodeObject in delay.ChildNodes) sounds.AddRange(HandleSoundTree(nodeObject.Load<USoundNode>(), offsetTime + delay.GetOrDefault("DelayMin", delay.GetOrDefault<float>("DelayMax"))));

                    break;
                }
                case USoundNodeRandom random:
                {
                    var index = Random.Shared.Next(0, random.ChildNodes.Length);
                    sounds.AddRange(HandleSoundTree(random.ChildNodes[index].Load<USoundNode>(), offsetTime));
                    break;
                }

                case UFortSoundNodeLicensedContentSwitcher switcher:
                {
                    sounds.AddRange(HandleSoundTree(switcher.ChildNodes.Last().Load<USoundNode>(), offsetTime));
                    break;
                }
                case USoundNodeDialoguePlayer dialoguePlayer:
                {
                    var dialogueWaveParameter = dialoguePlayer.Get<FStructFallback>("DialogueWaveParameter");
                    var dialogueWave = dialogueWaveParameter.Get<UDialogueWave>("DialogueWave");
                    var contextMappings = dialogueWave.Get<FStructFallback[]>("ContextMappings");
                    var soundWave = contextMappings.First().Get<FPackageIndex>("SoundWave");
                    sounds.Add(CreateSound(soundWave));
                    break;
                }
                case not null:
                {
                    foreach (var nodeObject in node.ChildNodes) sounds.AddRange(HandleSoundTree(nodeObject.Load<USoundNode>(), offsetTime));

                    break;
                }
            }

            return sounds;
        }
    }


    public static Sound CreateSound(USoundNodeWavePlayer player, float timeOffset = 0)
    {
        return new Sound(player.SoundWave, timeOffset, player.GetOrDefault("bLooping", false));
    }

    public static Sound CreateSound(FPackageIndex soundWave, float timeOffset = 0)
    {
        return new Sound(soundWave, timeOffset, false);
    }
}

public class Sound
{
    public FPackageIndex SoundWave;
    public float Time;
    public bool Loop;

    public Sound(FPackageIndex soundWave, float time, bool loop)
    {
        SoundWave = soundWave;
        Time = time;
        Loop = loop;
    }
}
