# zsyncmake 0.6.2 fixtures

`ZsyncFileTests` compares `ZsyncFile.Create` with these files. They were made once with the real zsyncmake 0.6.2,
not written by hand.

## Tool

- Source: `zsync-0.6.2.tar.bz2` from <http://zsync.moria.org.uk/download/zsync-0.6.2.tar.bz2>, identical to
  Debian's `zsync_0.6.2.orig.tar.bz2`
  (SHA-256 `0b9d53433387aa4f04634a6c63a5efa8203070f2298af72a705f9be3dda65af2`).
- Built without installing it: `./configure && make CFLAGS="-O2 -std=gnu89 -fcommon -Wno-error"` (the flags only let
  the 2010 sources build with a current GCC). `./zsyncmake -V` prints `zsync v0.6.2`.

## Inputs

`lcg-<n>.bin` holds the first `<n>` bytes of this generator, which `LcgBytes` reproduces in the tests:

```python
import sys
n = int(sys.argv[1])
s = 1
out = bytearray(n)
for i in range(n):
    s = (s * 1103515245 + 12345) & 0xFFFFFFFF
    out[i] = (s >> 16) & 0xFF
sys.stdout.buffer.write(out)
```

## Command

```sh
python3 lcg.py <n> > lcg-<n>.bin
zsyncmake -f Sample-x86_64.AppImage -u Sample-x86_64.AppImage -o lcg-<n>.zsync < lcg-<n>.bin
```

The input comes from standard input, so zsyncmake writes no `MTime` header, as `ZsyncFile` does not.

For `n = 100000001` the output (171082 bytes, 4096-byte blocks) is not kept: the test checks its SHA-256,
`723ec73f679baf7c5fc259f1ce38f647e5a9c0b7870323beb97f8dcc544db817`.
