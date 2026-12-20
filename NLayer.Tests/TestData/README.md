# Test data

Small MP3s encoded from synthetic noise, used where the tests need real
encoder output: streams whose Layer III main data really reaches back through
the bit reservoir, and audio that isn't silence, so sample alignment can be
checked.

The source is pink noise gated on and off every 0.2 s, so the encoder saves
bits in the quiet parts and spends them in the loud ones. Main data reaches up
to 8 frames back in both files.

| File | Format | Gapless tag |
| --- | --- | --- |
| `stereo48k32.mp3` | MPEG-1 Layer III, 48 kHz stereo, 32 kbps CBR, 3 s | LAME tag from FFmpeg (`Lavf lame`), delay 576, padding 576 |
| `mono24k8.mp3` | MPEG-2 Layer III, 24 kHz mono, 8 kbps CBR, 3 s | LAME tag from FFmpeg (`Lavf lame`), delay 576, padding 576 |

Made with FFmpeg 6.1.1 (libmp3lame 3.100):

```sh
SRC="anoisesrc=c=pink:a=0.6:d=3:seed=7,volume='if(lt(mod(t\,0.4)\,0.2)\,1\,0.03)':eval=frame"
FLAGS="-id3v2_version 0 -map_metadata -1 -fflags +bitexact -flags:a +bitexact"
ffmpeg -f lavfi -i "$SRC" -ac 2 -ar 48000 -c:a libmp3lame -b:a 32k $FLAGS stereo48k32.mp3
ffmpeg -f lavfi -i "$SRC" -ac 1 -ar 24000 -c:a libmp3lame -b:a 8k  $FLAGS mono24k8.mp3
```

Each file starts with the `Info` frame that carries the LAME tag. The tests
make an untagged copy by dropping that frame, and other variants by patching
the tag (encoder name, padding).
