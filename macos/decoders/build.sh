#!/bin/zsh
# Rebuilds the programs in src/FortnitePorting/Assets/Dependencies/mac.
#
#   macos/decoders/build.sh [work-dir]
#
# Needs git, cmake, ninja, and zig on the PATH or in ZIG (`pip download ziglang` has it). Every program links only
# against what macOS itself has.
set -e
HERE="$(cd "$(dirname "$0")" && pwd -P)"; OUT="$HERE/../../src/FortnitePorting/Assets/Dependencies/mac"
WORK="${1:-$(mktemp -d)}"; ZIG="${ZIG:-zig}"; mkdir -p "$WORK"; cd "$WORK"

fetch() { [ -d "$2" ] || git clone -q "$1" "$2"; git -C "$2" checkout -q "$3"; }
fetch https://github.com/jart/blink.git blink 5d4016be77e8b9284dbf0e73e46b07d3a0484624
fetch https://github.com/vgmstream/vgmstream.git vgmstream d9875b1fff307e4759dfb85e49e3d5e6fb196f7c

# radadrive: the program that runs radadec.exe's decoder. Pages of 64K, because Blink maps it onto the Mac's own memory.
# CPUFLAGS keeps the decoder on its SSE2 code, which gives the same bytes as its AVX code.
"$ZIG" cc -target x86_64-linux-musl -mcpu=x86_64 -O2 -static -s -DCPUFLAGS=0x3 \
    -Wl,-z,common-page-size=65536,-z,max-page-size=65536 -o "$OUT/radadrive" "$HERE/radadrive.c"

# Blink, without its makefile (which wants GNU make 4)
cd blink; ./configure >/dev/null; mkdir -p ../blink-o
flags=(-arch arm64 -mmacosx-version-min=11.0 -fno-common -O2 -Wno-strict-aliasing -iquote. -D_FILE_OFFSET_BITS=64
    -D_DARWIN_C_SOURCE -D_DEFAULT_SOURCE -D_BSD_SOURCE -D_GNU_SOURCE -DNDEBUG -w '-DCONFIG_ARGUMENTS=""'
    '-DBLINK_VERSION="dev"' '-DBLINK_COMMITS="0"' '-DBLINK_GITSHA="5d4016b"' '-DBUILD_TIMESTAMP=""' '-DBUILD_MODE=""'
    '-DBUILD_TOOLCHAIN=""' '-DBLINK_UNAME_V="POSIX"')
n=0
for f in blink/*.c; do
    name=${f:t:r}; extra=()
    case $name in
        blinkenlights) continue ;;
        uop|avxjit) extra=(-fno-stack-protector -fno-sanitize=all -fomit-frame-pointer) ;;
        sse2) extra=(-O3) ;;
    esac
    cc $flags $extra -c $f -o ../blink-o/$name.o &
    (( ++n % 8 == 0 )) && wait
done
wait; cd ..
rm -f blink.a; ar rcs blink.a $(ls blink-o/*.o | grep -v '/blink.o$')
cc -arch arm64 -mmacosx-version-min=11.0 -Wl,-dead_strip blink-o/blink.o blink.a -lz -lm -o "$OUT/blink"

# vgmstream, without the libraries its own Mac build expects to find in Homebrew
cmake -S vgmstream -B vgmstream-b -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_OSX_ARCHITECTURES=arm64 \
    -DCMAKE_OSX_DEPLOYMENT_TARGET=11.0 -DBUILD_CLI=ON -DBUILD_V123=OFF -DBUILD_AUDACIOUS=OFF -DUSE_MPEG=OFF \
    -DUSE_VORBIS=OFF -DUSE_FFMPEG=OFF -DUSE_G7221=OFF -DUSE_G719=OFF -DUSE_ATRAC9=OFF -DUSE_CELT=OFF -DUSE_SPEEX=OFF >/dev/null
ninja -C vgmstream-b vgmstream_cli >/dev/null
cp vgmstream-b/cli/vgmstream-cli "$OUT/vgmstream-cli"

chmod 755 "$OUT"/*
otool -L "$OUT/blink" "$OUT/vgmstream-cli" | grep -vE '^/|/usr/lib/' && { echo "a program links outside macOS" >&2; exit 1; }
echo built
