using System;
using System.IO;

namespace Munt.NET;

/// <summary>
/// ISynthEngine backed by mt32emu (the Munt project) — a circuit-level
/// emulator of the Roland MT-32 and CM-32L hardware synthesizers. This is
/// the gold standard for authentic Ultima Underworld music: the games were
/// composed on these units, and every other backend (SoundFont, OPL) is a
/// compromise relative to what the sound designers heard in the studio.
/// </summary>
/// <remarks>
/// <para>Unlike a SoundFont synth, mt32emu is not a sample player — it
/// emulates the MT-32's LA synthesis engine (partial combining, TVA/TVF
/// envelopes, reverb unit etc.) and requires the original ROM images
/// (a control ROM and a PCM ROM) to boot. These ROMs are copyrighted and
/// must be supplied by the user.</para>
/// <para>Note: consumers on .NET Core 3.0+ should register a
/// DllImportResolver on <c>typeof(Mt32EmuSynth).Assembly</c> before
/// constructing this engine, to resolve the libmt32emu native library.
/// This library targets netstandard2.0 which doesn't expose
/// <see cref="System.Runtime.InteropServices.NativeLibrary"/>, so the
/// setup must be done by the host.</para>
/// </remarks>
public sealed class Mt32EmuEngine : ISynthEngine
{
    private readonly Mt32EmuSynth _synth;

    /// <summary>
    /// Construct the engine by locating a control-ROM / PCM-ROM pair in
    /// <paramref name="romDirectory"/> and booting mt32emu with them.
    /// </summary>
    /// <param name="romDirectory">
    /// Folder containing the MT-32 / CM-32L ROM images. Both "standard"
    /// filenames (<c>CM32L_CONTROL.ROM</c> + <c>CM32L_PCM.ROM</c>) and
    /// MAME-style versioned filenames (<c>cm32l_ctrl_1_02.rom</c> etc.)
    /// are accepted — see <see cref="FindRoms"/> for the full list.
    /// </param>
    /// <param name="sampleRate">Output sample rate in Hz.</param>
    /// <exception cref="InvalidOperationException">No matching ROM pair found.</exception>
    public Mt32EmuEngine(string romDirectory, int sampleRate = 44100)
    {
        var roms = FindRoms(romDirectory);
        if (roms == null)
            throw new InvalidOperationException(
                $"CM-32L/MT-32 ROM files not found in '{romDirectory}'. " +
                "Need control+pcm ROM pair.");

        _synth = new Mt32EmuSynth();
        try
        {
            _synth.LoadRoms(roms.Value.control, roms.Value.pcm);
            _synth.SetSampleRate(sampleRate);
            _synth.Open();
        }
        catch
        {
            _synth.Dispose();
            throw;
        }
    }

    public void PlayMsg(uint msg) => _synth.PlayMsg(msg);

    public void PlaySysex(byte[] data) => _synth.PlaySysex(data);

    public void Render(short[] buffer, uint frameCount)
        => _synth.Render(buffer, frameCount);

    /// <inheritdoc/>
    public void Reset()
    {
        // All-notes-off on all 16 channels. The packed message is:
        //   byte 0 = 0xB0 | channel  — Control Change status
        //   byte 1 = 0x7B (CC 123)   — "All Notes Off"
        //   byte 2 = 0x00            — value (unused for CC 123)
        // mt32emu handles the release envelope from there; we don't also
        // send All Sound Off because on the MT-32 that's an abrupt, audible
        // cut whereas All Notes Off lets notes release naturally — the next
        // track's intro will mask any brief overlap.
        for (byte ch = 0; ch < 16; ch++)
        {
            uint msg = (uint)(0xB0 | ch) | (0x7Bu << 8);
            _synth.PlayMsg(msg);
        }
    }

    public void Dispose() => _synth.Dispose();

    /// <summary>
    /// Probe <paramref name="dir"/> for a usable control-ROM / PCM-ROM pair.
    /// </summary>
    /// <remarks>
    /// Each entry in <c>namePairs</c> is a (control, pcm) filename pair — we
    /// try them in order and return the first pair where both files exist.
    /// CM-32L pairs come first so a user with both CM-32L and MT-32 ROMs
    /// gets the fuller CM-32L instrument set (superset of MT-32). Within
    /// each family we prefer the standard uppercase filename, then fall
    /// through to MAME-style versioned names. Returns null if no pair is
    /// complete, signalling the caller to throw.
    /// </remarks>
    private static (string control, string pcm)? FindRoms(string dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return null;

        var namePairs = new[]
        {
            ("CM32L_CONTROL.ROM", "CM32L_PCM.ROM"),
            ("cm32l_ctrl_1_02.rom", "cm32l_pcm.rom"),
            ("cm32l_ctrl_1_00.rom", "cm32l_pcm.rom"),
            ("MT32_CONTROL.ROM", "MT32_PCM.ROM"),
            ("mt32_ctrl_1_07.rom", "mt32_pcm.rom"),
            ("mt32_ctrl_1_06.rom", "mt32_pcm.rom"),
            ("mt32_ctrl_1_05.rom", "mt32_pcm.rom"),
            ("mt32_ctrl_1_04.rom", "mt32_pcm.rom"),
        };

        foreach (var (ctrl, pcm) in namePairs)
        {
            var ctrlPath = Path.Combine(dir, ctrl);
            var pcmPath = Path.Combine(dir, pcm);
            if (File.Exists(ctrlPath) && File.Exists(pcmPath))
                return (ctrlPath, pcmPath);
        }

        return null;
    }
}
