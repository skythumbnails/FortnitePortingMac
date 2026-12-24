// Runs the RADA decoder inside upstream's radadec.exe (Windows x86-64) without Windows.
//
// Maps the exe at its preferred base, gives the few C runtime imports its decoder needs, and calls the two decoder
// functions its main() uses. Built as a static x86-64 Linux program and run by Blink on Apple Silicon.
//
// usage: radadrive radadec.exe input.rada output.wav
#include <fcntl.h>
#include <math.h>
#include <stdint.h>
#include <string.h>
#include <sys/mman.h>
#include <unistd.h>

#define MS __attribute__((ms_abi))
#define BASE 0x140000000ull
#define U16(p) (*(const uint16_t *)(p))
#define U32(p) (*(const uint32_t *)(p))
#define U64(p) (*(const uint64_t *)(p))

static void say(const char *text) { if (write(2, text, strlen(text)) < 0) _exit(1); }
static void die(const char *what) { say("rada: "); say(what); say("\n"); _exit(1); }

// The program handles one sound and exits, so memory is never given back. mmap picks every address itself: Blink maps
// guest memory straight onto the Mac's, whose pages are 16K, and refuses the 4K-aligned addresses libc's malloc asks for.
static void *alloc(size_t n) {
    static uint8_t *at, *end;
    n = (n + 63) & ~(size_t)63;
    if (n > (size_t)(end - at)) {
        size_t chunk = (n + 0x100000 + 0xffff) & ~(size_t)0xffff;
        at = mmap(0, chunk, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANON, -1, 0);
        if (at == MAP_FAILED) die("out of memory");
        end = at + chunk;
    }
    void *p = at; at += n; return p; // fresh pages, so already zero
}

static MS void *x_memset(void *d, int c, size_t n) { return memset(d, c, n); }
static MS void *x_memcpy(void *d, const void *s, size_t n) { return memcpy(d, s, n); }
static MS void *x_memmove(void *d, const void *s, size_t n) { return memmove(d, s, n); }
static MS int x_memcmp(const void *a, const void *b, size_t n) { return memcmp(a, b, n); }
static MS void *x_malloc(size_t n) { return alloc(n); }
static MS void x_free(void *p) { (void)p; }
static MS float x_sqrtf(float v) { return sqrtf(v); }
static MS void *x_iob(unsigned i) { (void)i; return 0; }
static MS int x_vfprintf(void) { return 0; } // the decoder's own messages; failures are reported by the return values
static MS void x_trap(void) { die("the decoder called a Windows function that is not provided"); }

static const struct { const char *name; void *fn; } imports[] = {
    {"memset", x_memset}, {"memcpy", x_memcpy}, {"memmove", x_memmove}, {"memcmp", x_memcmp}, {"malloc", x_malloc},
    {"free", x_free}, {"sqrtf", x_sqrtf}, {"__acrt_iob_func", x_iob}, {"__stdio_common_vfprintf", x_vfprintf},
};

static uint8_t *slurp(const char *path, size_t *size) {
    int f = open(path, O_RDONLY);
    off_t n = f < 0 ? -1 : lseek(f, 0, SEEK_END);
    if (n < 0 || lseek(f, 0, SEEK_SET) != 0) die("cannot open an input file");
    uint8_t *data = alloc(n + 64);
    for (off_t at = 0; at < n;) {
        ssize_t got = read(f, data + at, n - at);
        if (got <= 0) die("cannot read an input file");
        at += got;
    }
    close(f); *size = n; return data;
}

static void spill(int f, const uint8_t *data, size_t n) {
    while (n) {
        ssize_t put = write(f, data, n);
        if (put <= 0) die("cannot write the output file");
        data += put; n -= put;
    }
}

static uint8_t *load(const char *path) {
    size_t size; uint8_t *file = slurp(path, &size);
    if (size < 0x400 || U16(file) != 0x5a4d) die("not a Windows program");
    const uint8_t *pe = file + U32(file + 0x3c), *opt = pe + 24;
    if (U32(pe) != 0x4550 || U16(pe + 4) != 0x8664 || U64(opt + 24) != BASE) die("unexpected Windows program");
    // the offsets used below belong to exactly this build of radadec.exe
    if (U32(opt + 16) != 0x1e88c || U32(opt + 56) != 0x4d000) die("unknown version of radadec.exe");
    uint8_t *img = mmap((void *)BASE, U32(opt + 56), PROT_READ | PROT_WRITE | PROT_EXEC, MAP_PRIVATE | MAP_ANON | MAP_FIXED, -1, 0);
    if (img != (uint8_t *)BASE) die("cannot map the decoder");
    memcpy(img, file, U32(opt + 60));
    const uint8_t *sec = opt + U16(pe + 20);
    for (int i = 0; i < U16(pe + 6); i++, sec += 40) memcpy(img + U32(sec + 12), file + U32(sec + 20), U32(sec + 16));
    for (const uint8_t *d = img + U32(opt + 112 + 8); U32(d + 12); d += 20)
        for (uint64_t *names = (uint64_t *)(img + U32(d)), *slot = (uint64_t *)(img + U32(d + 16)); *names; names++, slot++) {
            const char *name = (const char *)img + (*names & 0x7fffffff) + 2;
            *slot = (uint64_t)x_trap;
            for (size_t k = 0; k < sizeof imports / sizeof *imports; k++)
                if (!strcmp(name, imports[k].name)) *slot = (uint64_t)imports[k].fn;
        }
    img[0x1f380] = 0xc3; // __chkstk reads Windows' thread block; the stack here needs no probing
    return img;
}

typedef MS uint8_t (*create_fn)(const uint8_t *src, uint32_t size, void **decoder, void *unused, uint32_t *header_size);
typedef struct { uint32_t unused, consumed, produced, frames; } result;
typedef MS result *(*decode_fn)(result *res, const uint8_t *src, uint32_t size, uint8_t *out, uint32_t out_size, uint32_t channels, void *decoder);

int main(int argc, char **argv) {
    if (argc != 4) die("usage: radadrive radadec.exe input.rada output.wav");
    size_t size; uint8_t *src = slurp(argv[2], &size);
    if (size < 0x28 || size > 0x7fffffff || U32(src) != 0x52414441 || src[8] > 1 || src[9] == 0 || src[9] > 32 || src[15] > 3)
        die("not a RADA sound");
    static const uint32_t rates[] = {24000, 32000, 44100, 48000};
    uint32_t channels = src[9], rate = rates[src[15]];
    uint64_t want = U64(src + 16) * channels * 2;
    if (!want || want > 0x7fffff00) die("the sound's length is not usable");

    uint8_t *img = load(argv[1]);
#ifdef CPUFLAGS
    *(uint32_t *)(img + 0x48600) = CPUFLAGS;
#endif
    void *decoder = 0; uint32_t at = 0;
    if (!((create_fn)(img + 0x1220))(src, size, &decoder, 0, &at) || !decoder) die("the sound's header could not be read");

    // Seek tables sit between blocks and have to be left out: "SEEK", 1, a 16-bit count, then 10 + 4 * count bytes. The
    // next block starts with 0x55. radadec.exe looks for the first 0x55 instead, which can be inside the table: some
    // sounds then don't decode at all. That search is only the fallback here.
    uint8_t *data = alloc(size + 64); uint32_t n = 0; int skip = 0;
    for (size_t i = at; i < size; i++) {
        if (!skip) {
            if (i + 7 < size && U32(src + i) == 0x4b454553) {
                size_t end = i + 17 + 4 * (size_t)(src[i + 5] | src[i + 6] << 8);
                if (src[i + 4] == 1 && (end == size || end < size && src[end] == 0x55)) { i = end - 1; continue; }
                skip = 1; continue;
            }
            data[n++] = src[i];
        } else if (i + 2 < size && src[i] == 0x55) { skip = 0; data[n++] = 0x55; }
    }
    uint8_t *pcm = alloc(want);
    result res = {0};
    ((decode_fn)(img + 0x19d0))(&res, data, n, pcm, want, channels, decoder);
    if (!res.produced || res.produced > want) die("nothing could be decoded");

    uint8_t head[44]; uint32_t bytes = res.produced;
    memcpy(head, "RIFF\0\0\0\0WAVEfmt ", 16); memcpy(head + 36, "data", 4);
    *(uint32_t *)(head + 4) = bytes + 36; *(uint32_t *)(head + 16) = 16; *(uint16_t *)(head + 20) = 1;
    *(uint16_t *)(head + 22) = channels; *(uint32_t *)(head + 24) = rate; *(uint32_t *)(head + 28) = rate * channels * 2;
    *(uint16_t *)(head + 32) = channels * 2; *(uint16_t *)(head + 34) = 16; *(uint32_t *)(head + 40) = bytes;
    int f = open(argv[3], O_WRONLY | O_CREAT | O_TRUNC, 0644);
    if (f < 0) die("cannot write the output file");
    spill(f, head, 44); spill(f, pcm, bytes);
    if (close(f)) die("cannot write the output file");
    return 0;
}
