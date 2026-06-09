using System;
using System.Collections.Generic;
using System.IO;

namespace Munt.NET;

/// <summary>
/// Real-time player for XMI (eXtended MIDI) data — the Miles Design format
/// used by Origin's late-80s / early-90s games including Ultima Underworld.
/// </summary>
/// <remarks>
/// <para>XMI differs from standard SMF in two ways that matter here:
/// a fixed 120 Hz timing base (so one "tick" = 1/120 s regardless of tempo),
/// and note-on events that carry their own duration inline — parsing emits
/// a synthetic NoteOff event at the appropriate later tick. The sequencer
/// that does that lives in <see cref="XmiSequencer"/>; this class consumes
/// the flat MidiEvent list it produces.</para>
/// <para>Contrast with <c>XmiSequencer.RenderXmiToPcm</c>, which renders a
/// full XMI offline into a PCM buffer. XmiPlayer is the real-time
/// counterpart: it advances a sample-accurate tick cursor, fires events as
/// they fall due, and renders PCM in arbitrary-sized chunks between them.
/// This lets callers pump audio a few milliseconds at a time into a stream
/// generator, with immediate response to Load/Stop/Loop.</para>
/// <para>Not thread-safe — callers must serialise their own access.</para>
/// </remarks>
public sealed class XmiPlayer : IDisposable
{
    private readonly ISynthEngine _synth;
    private readonly int _sampleRate;
    // Ticks advanced per PCM sample. XMI runs at a fixed 120 Hz tick rate,
    // so at 44.1 kHz this is ~0.00272 ticks/sample.
    private readonly double _ticksPerSample;

    private List<XmiSequencer.MidiEvent>? _events;
    private int _nextEventIdx;
    private double _currentTick;
    // Last tick at which an event fires (or a small positive value if all
    // events are at tick 0). Used to extend the render past the final event
    // and to protect the loop from spinning on zero-length tracks.
    private double _endTick;
    // Set when a non-looping track plays past its final event and tail.
    // Distinct from "no track loaded" (_events == null) because the synth
    // may still be rendering natural decay; this flag is what IsPlaying
    // surfaces to callers waiting for end-of-track to sequence the next one.
    private bool _finished;
    private bool _disposed;

    /// <summary>If true, playback restarts from tick 0 after the last event.</summary>
    public bool Loop { get; set; }

    /// <summary>
    /// True while a track is loaded and has not yet played past its final
    /// event. For looping tracks this stays true indefinitely; for
    /// non-looping tracks it flips to false once the tail has been rendered.
    /// Use this to drive end-of-track sequencing (e.g. picking the next
    /// theme to load) without polling the event list directly.
    /// Also returns false if the loaded XMI parsed to zero events.
    /// </summary>
    public bool IsPlaying => _events != null && _events.Count > 0 && !_finished;

    /// <summary>
    /// Create a player bound to a synth engine. The engine is not owned by
    /// the player — callers dispose it separately.
    /// </summary>
    public XmiPlayer(ISynthEngine synth, int sampleRate = 44100)
    {
        _synth = synth ?? throw new ArgumentNullException(nameof(synth));
        _sampleRate = sampleRate;
        _ticksPerSample = 120.0 / sampleRate;
    }

    /// <summary>Load from disk — convenience wrapper around the byte[] overload.</summary>
    public void Load(string xmiFilePath) => Load(File.ReadAllBytes(xmiFilePath));

    /// <summary>
    /// Parse an XMI byte stream and begin playback from tick 0. Resets the
    /// synth first so any notes still ringing from a previous track do not
    /// bleed into the new one.
    /// </summary>
    public void Load(byte[] xmiData)
    {
        CheckDisposed();
        // Reset synth state so any notes still ringing from a previous track
        // don't carry over into the new one.
        _synth.Reset();
        _events = XmiSequencer.ParseXmi(xmiData);
        _nextEventIdx = 0;
        _currentTick = 0;
        _endTick = 0;
        _finished = false;
        if (_events.Count > 0)
        {
            uint maxTick = 0;
            foreach (var e in _events)
                if (e.Tick > maxTick) maxTick = e.Tick;
            // Ensure at least one sample of progression per loop so loop mode can't spin.
            // Loop protection: if every event is at tick 0 (rare but legal —
            // e.g. an XMI containing only program changes and a release),
            // maxTick is 0 and the loop branch would immediately be "past
            // the end", spinning without advancing the buffer. Forcing
            // _endTick to at least one sample's worth of ticks guarantees
            // Render consumes at least one sample per loop iteration.
            _endTick = Math.Max(maxTick, _ticksPerSample);
        }
    }

    /// <summary>
    /// Fill <paramref name="buffer"/> with stereo interleaved int16 PCM for
    /// <paramref name="frameCount"/> frames. Advances the tick cursor by
    /// <c>frameCount * _ticksPerSample</c> and fires any events whose tick
    /// has been reached.
    /// </summary>
    /// <remarks>
    /// Core algorithm per iteration:
    ///   1. If the next event is in the future, render PCM up to its tick
    ///      (or up to <paramref name="frameCount"/>, whichever is smaller).
    ///   2. If the next event is due (ticksUntilEvent &lt;= 0), fire it and loop.
    ///   3. If all events have fired, render the "tail" until _endTick; then
    ///      either loop (reset synth + rewind) or silence-fill and return.
    /// The synth reset on loop boundary is essential — it sends all-notes-off
    /// so notes that were still ringing at the end of the last iteration
    /// don't continue indefinitely into the next one.
    /// </remarks>
    public void Render(short[] buffer, int frameCount)
    {
        CheckDisposed();

        if (_events == null || _events.Count == 0)
        {
            Array.Clear(buffer, 0, Math.Min(buffer.Length, frameCount * 2));
            return;
        }

        int samplesRemaining = frameCount;
        int outputOffset = 0;

        while (samplesRemaining > 0)
        {
            if (_nextEventIdx >= _events.Count)
            {
                // All events fired — render tail until end tick.
                double ticksRemaining = _endTick - _currentTick;
                if (ticksRemaining > 0)
                {
                    int samplesUntilEnd = (int)Math.Ceiling(ticksRemaining / _ticksPerSample);
                    int tailChunk = Math.Min(samplesRemaining, samplesUntilEnd);
                    if (tailChunk > 0)
                    {
                        RenderChunk(buffer, outputOffset, tailChunk);
                        _currentTick += tailChunk * _ticksPerSample;
                        outputOffset += tailChunk * 2;
                        samplesRemaining -= tailChunk;
                    }
                    continue;
                }

                if (Loop)
                {
                    _nextEventIdx = 0;
                    _currentTick = 0;
                    _synth.Reset();
                    continue;
                }
                else
                {
                    RenderChunk(buffer, outputOffset, samplesRemaining);
                    _finished = true;
                    return;
                }
            }

            var evt = _events[_nextEventIdx];
            double ticksUntilEvent = evt.Tick - _currentTick;

            if (ticksUntilEvent <= 0)
            {
                FireEvent(evt);
                _nextEventIdx++;
                continue;
            }

            int samplesUntilEvent = (int)Math.Ceiling(ticksUntilEvent / _ticksPerSample);
            int chunk = Math.Min(samplesRemaining, samplesUntilEvent);

            if (chunk > 0)
            {
                RenderChunk(buffer, outputOffset, chunk);
                _currentTick += chunk * _ticksPerSample;
                outputOffset += chunk * 2;
                samplesRemaining -= chunk;
            }
        }
    }

    /// <summary>uint overload matching the <see cref="ISynthEngine.Render"/> shape.</summary>
    public void Render(short[] buffer, uint frameCount) => Render(buffer, (int)frameCount);

    /// <summary>
    /// Stop playback, clear the event list, and silence the synth. After
    /// this <see cref="IsPlaying"/> returns false and Render will emit zeros
    /// until the next <see cref="Load(byte[])"/>.
    /// </summary>
    public void Stop()
    {
        CheckDisposed();
        _events = null;
        _nextEventIdx = 0;
        _currentTick = 0;
        // Defensive: _events = null already makes IsPlaying false today, but
        // clearing _finished here keeps the field coherent in case IsPlaying
        // is refactored to drop the _events != null guard.
        _finished = false;
        _synth.Reset();
    }

    /// <summary>Marks the player disposed. Does not dispose the backing synth engine.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
    }

    private void CheckDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(XmiPlayer));
    }

    private void FireEvent(XmiSequencer.MidiEvent evt)
    {
        if (evt.Data[0] == 0xF0)
        {
            _synth.PlaySysex(evt.Data);
        }
        else
        {
            uint msg = evt.Data[0];
            if (evt.Data.Length > 1) msg |= (uint)(evt.Data[1] << 8);
            if (evt.Data.Length > 2) msg |= (uint)(evt.Data[2] << 16);
            _synth.PlayMsg(msg);
        }
    }

    // Scratch buffer for synth output. ISynthEngine.Render writes a
    // contiguous block starting at index 0; we then memcpy that into the
    // caller's buffer at an arbitrary offset. Doing this avoids pushing a
    // per-call offset parameter through the synth-engine API (which would
    // have to be supported by every backend — mt32emu, MeltySynth, AdlMidi
    // — each with slightly different buffer conventions). Grown on demand.
    private short[]? _scratch;
    private void RenderChunk(short[] dest, int sampleOffset, int frameCount)
    {
        int neededSamples = frameCount * 2;
        if (_scratch == null || _scratch.Length < neededSamples)
            _scratch = new short[neededSamples];

        _synth.Render(_scratch, (uint)frameCount);

        Array.Copy(_scratch, 0, dest, sampleOffset, neededSamples);
    }
}
