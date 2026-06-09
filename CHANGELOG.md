# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [0.2.2] - Unreleased

### Fixed

- `XmiPlayer.IsPlaying` now flips to `false` once a non-looping track has played
  past its final event. Previously it only flipped on an explicit `Stop()`
  call, leaving `IsPlaying == true` forever after a natural end-of-track.
  Consumers driving end-of-track sequencing (e.g. picking the next theme to
  load) can now poll `IsPlaying` directly instead of tracking elapsed time as
  a workaround. ([#1](https://github.com/abedegno/Munt.NET/issues/1))

### Changed

- Behaviour change for consumers that relied on the old `IsPlaying` semantics:
  if you were checking `IsPlaying` only to discover that it never flipped
  false for non-looping tracks, you can drop the workaround.

## [0.2.1] - 2026-04-12

### Fixed

- `XmiPlayer.Load` now resets the synth before parsing the new event list, so
  notes still ringing from a previous track no longer bleed into the new one.

## [0.2.0] - 2026-04-12

### Added

- `XmiPlayer`: stateful real-time XMI sequencer that consumes an
  `ISynthEngine` and renders PCM in arbitrary-sized chunks. Supports Load,
  Stop, and a `Loop` toggle.
- `Mt32EmuEngine`: `ISynthEngine` implementation backed by libmt32emu for
  Roland MT-32 / CM-32L emulation.
- `ISynthEngine` interface: backend-agnostic abstraction over real-time
  synthesizer engines.

## [0.1.0] - 2026-04-08

### Added

- Initial release: managed wrapper around libmt32emu with `Mt32EmuSynth`.
