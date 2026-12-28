# NLayer Release Notes

Release notes are organised newest-first. The release workflow extracts the
section matching the version being shipped:

- **Final releases** (triggered by pushing a `vX.Y.Z` tag) use the
  `### X.Y.Z (date)` section and fail if it is missing — rename
  `### Unreleased` to the versioned heading before tagging.
- **Pre-releases** (manual workflow dispatch) use the `### Unreleased`
  section if present; otherwise the package ships with empty release notes.

<!-- Lines wrapped in HTML comments are stripped before the notes reach NuGet
     and the GitHub Release, so use them for contributor-facing reminders. -->

### Unreleased

- **Fixed wrong samples in 24 kHz Layer III files.** Long scalefactor band 17
  ended at line 330 instead of 332 (ISO 13818-3 table B.2). Lines 330 and 331
  took band 18's scalefactor, and a Huffman region starting at that boundary
  switched tables two lines early, which garbled the higher lines.

### 3.1.1 (21 Dec 2026)

- **Fixed Layer III frames being refused after a seek although their main data
  had arrived.** When the bit reservoir refused a frame (its main data began
  before the seek), it also discarded the bytes it had buffered, so the frames
  after it looked short of data too. Runs of refused frames outlasted the seek
  pre-roll, mostly in VBR files: about 0.5% of seeks in V2 and V4 music landed on
  the wrong audio, and through NAudio's `Mp3FileReaderBase` (which pre-rolls
  less) 11-18%, a few frames ahead of the position.
- **Fixed MP3s with junk before the first frame reading as silent or at the
  wrong sample rate.** A byte pattern in the junk that passed as a frame header
  was taken as the first frame, setting the stream's format from it; decoding
  it could also end the stream before any audio. The first frame must now be
  followed by a matching frame where its length says.

### 3.1.0 (20 Dec 2026)

- **Fixed Layer III short blocks scaling the top scalefactor band with the
  wrong window's gain** (issue #64). In band 12 (above about 15.6 kHz at
  44.1 kHz), lines in windows 1 and 2 were dequantized with window 0's
  `subblock_gain`, so frames whose windows had different subblock gains
  decoded those high frequencies at the wrong level. Thanks @Screaminlean for
  the report and fix.
- **Fixed Layer III intensity stereo in short blocks** (issue #65). The top
  scalefactor band (band 12) was processed at band 11's position, so band 11
  was processed twice and band 12 not at all, and it was intensity-coded even
  where the right channel had data. The search for where intensity coding
  starts in each window also stopped after one band, so windows could be
  intensity-coded over right-channel data.
- **Fixed Layer III intensity stereo in long and mixed blocks, and in MPEG-2**
  (issue #67). Long blocks ignored right-channel data in the top 33 lines and
  always intensity-coded the top band; mixed blocks could leave their long
  part without mid/side processing. In MPEG-2 (16-24 kHz) and MPEG-2.5,
  intensity positions from 7 up were treated as illegal and the real illegal
  value was ignored, and the intensity scale was taken from the left channel
  instead of the right.
- **Fixed MPEG-2 Layer III mixed blocks** using the wrong long/short split
  (line 54 instead of 36) and reading 8 long-band scalefactors instead of 6
  (issue #67).
- **Fixed MPEG-2.5 8 kHz Layer III short and mixed blocks** (issue #70). Short
  blocks switched Huffman tables at line 36 instead of 72, so lines 36-71 were
  decoded with the wrong table. Mixed blocks left lines 36-71 out of both the
  long and the short part, so they kept the previous granule's data; they are
  now part of the long part, as in FFmpeg.
- **Gapless trimming now follows the LAME spec** (#73). A LAME tag's `delay`
  is the encoder's delay only, so the decoder now also skips the Layer III
  filterbank's 529 samples and trims `padding - 529` at the end. Output from
  LAME-tagged files used to start with 529 samples of warm-up and stop 529
  samples before the real end. The trimmed `Length` is unchanged (it is clamped
  when the padding is under 529, so it never exceeds what can be read).
- **MP3s encoded by FFmpeg are now trimmed** (#73). Their LAME tag carries
  FFmpeg's encoder name (`Lavc...`, `Lavf...`) and was ignored. Delay and
  padding now always come from one source: the LAME tag, else iTunSMPB.
- **Seeking lands on the exact sample** (#73). `Position` now counts in the
  trimmed timeline, and a seek resumes on exactly the requested sample instead
  of a frame boundary. A seek pre-rolls as many frames as the stream's bit
  reservoir can reach back (up to 25 at 8 kbps), so the target frame is no
  longer dropped; it used to resume playback a frame late at low bitrates and
  after a VBR seek. Seeking past the end now always throws
  `ArgumentOutOfRangeException`; seeking to `Length` is allowed.
- **Fixed a frame decoded from stale bit-reservoir bytes** after a seek or
  resync, audible as a burst of noise, when its main data reached back past the
  reset (#73). Such frames are now skipped.

Thanks @christosk92 for the gapless and seeking work, checked sample by sample
against FFmpeg.

### 3.0.1 (4 Nov 2026)

- **Fixed Layer III frames being dropped or decoded as noise** when a frame's
  main data filled the bit reservoir exactly to the end of its ring buffer
  (issue #59). The following frame was mistaken for the start of the stream.
  Constant-bitrate 48 kHz and 32 kHz files hit this on a fixed schedule (e.g.
  every 2048 frames at 320 kbps); padded 44.1 kHz streams hit it occasionally.
  Thanks @SeisaFuko for the detailed report.

### 3.0.0 (27 Aug 2026)

- **`NLayer.NAudioSupport` now targets NAudio 3** (`NAudio.Core` 3.0.1). NAudio 3
  dropped .NET Framework and `netstandard2.0`, so this package is now `net9.0`
  only. Consumers on NAudio 2, .NET Framework, Unity or Mono should stay on
  `NLayer.NAudioSupport` 2.x — mixing 3.x with an NAudio 2 install resolves
  `NAudio.Core` up to 3.x and fails at runtime rather than at compile time.
- `NLayer` itself is unchanged and still targets `netstandard2.0` and `net8.0`,
  so the decoder remains available on every platform it already supported. The
  major version bump only reflects the lockstep versioning of the two packages.
- `Mp3FrameDecompressor` and `ManagedMpegStream` now implement NAudio 3's
  `Span<byte>` overloads (`IMp3FrameDecompressor.DecompressFrame` and
  `Stream.Read`) directly. NAudio 3 calls the span overload for every frame, and
  its default implementation rents a pooled `byte[]` and copies through it; that
  round trip is now gone.
- `MpegFile.ReadSamples` and `MpegFrameDecoder.DecodeFrame` gained `Span<byte>`
  and `Span<float>` overloads to support the above. They are compiled into the
  `net8.0` asset only, so the `netstandard2.0` build keeps its dependency-free
  package graph.
- Added tests covering the NAudio bridge (`Mp3FrameDecompressor`,
  `ManagedMpegStream` and `Mp3FileReaderBase` end to end) against NAudio 3, and
  tests pinning the span paths to byte-for-byte parity with the array ones.
- Fixed reading from a non-seekable stream, broken since 2.0.1. Such a stream has
  no known sample count, which the end-of-stream trimming added in 2.0.1
  represented as `long.MaxValue`; subtracting the read position from it and
  truncating to `int` wrapped negative, so the very first read threw
  `ArgumentOutOfRangeException`.

### 2.0.1 (6 Jul 2026)

- Fixed Layer II decoding of grouped samples (closes #55). Three consecutive
  samples of a low-allocation subband are packed into one codeword; the decoder
  split it with the wrong radix (5/9/17 instead of 3/5/9), and two bit-allocation
  table entries named the wrong quantization class. Together these distorted
  Layer II audio — most audibly on low-bitrate MPEG-2 (LSF) streams — with loss of
  bass and added high-frequency noise. Thanks @tokula for the fix in #56.
- Added regression tests covering the grouped-sample radix and the corrected
  bit-allocation tables.

### 2.0.0 (28 Jun 2026)

- Modernised build: dropped `netstandard1.3`; packages now target
  `netstandard2.0` and `net8.0`.
- Unified `NLayer` and `NLayer.NAudioSupport` on a single version (2.0.0).
- Reproducible, deterministic builds with SourceLink, embedded sources,
  symbol packages (`.snupkg`) and an SPDX SBOM in each package.
- Packages now carry the `RepositoryUrl` and commit metadata (closes #31).
- Assemblies are now strong-named (closes #39).
- Packages now use the shared NAudio-family icon.
- Added GitHub Actions CI (build + test on every PR) and an automated
  release workflow (pre-release via dispatch, final release via `v*` tag)
  publishing to NuGet via trusted publishing (OIDC).
- Added an initial `NLayer.Tests` project.
- `NLayer.NAudioSupport` continues to target NAudio 2; NAudio 3 support
  will follow once the NAudio 3 API stabilises.
