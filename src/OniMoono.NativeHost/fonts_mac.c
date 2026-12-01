/* The crash window's fonts (SIL OFL 1.1, NOTICE.txt), the icon and the picture, in the macOS
 * executable (crash_window_linux.c): fonts_linux.S's blobs for clang's Mach-O assembler, which
 * build-mac.sh compiles beside the files it names. */

#define BLOB(name, file) \
    ".globl _" #name "\n.private_extern _" #name "\n_" #name ":\n.incbin \"" file "\"\nL" #name "_end:\n.p2align 3\n" \
    ".globl _" #name "_size\n.private_extern _" #name "_size\n_" #name "_size:\n.quad L" #name "_end - _" #name "\n.p2align 4\n"

__asm__(".section __TEXT,__const\n.p2align 4\n"
        BLOB(moono_font_regular, "Gabarito-Regular.ttf")
        BLOB(moono_font_medium, "Gabarito-Medium.ttf")
        BLOB(moono_font_semibold, "Gabarito-SemiBold.ttf")
        BLOB(moono_font_mono, "RedHatMono-Regular.ttf")
        BLOB(moono_icon, "Moo.ico")
        BLOB(moono_picture, "crash-moo.png")
        ".text\n");
