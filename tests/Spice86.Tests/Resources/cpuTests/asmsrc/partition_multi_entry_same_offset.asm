; Build: fasm partition_multi_entry_same_offset.asm ../partition_multi_entry_same_offset.bin
use16

; first (F000:0050) and second (F001:0050) share an offset in two segments. Both roots reach both, and
; each jumps to the other, so they are two entries of one shared method.
;
; Counters live in low RAM (segment 0). DS = 0 throughout.

start:
    mov ax, 0
    mov ds, ax
    mov ss, ax
    mov sp, 0x100
    mov word [0x00], 0              ; runs of first
    mov word [0x02], 0              ; runs of second

    mov cx, 3
    call 0xF000:root_a              ; first, second, three times
    mov cx, 3
    call 0xF000:root_b              ; the same without the first run of first
    hlt

root_a:
    jmp first

root_b:
    jmp 0xF001:0x0050

rb 0x50-$
first:
    inc word [0x00]
    jmp 0xF001:0x0050

rb 0x60-$
second:                             ; runs as F001:0050
    inc word [0x02]
    dec cx
    jz second_done
    jmp 0xF000:first
second_done:
    retf

; BIOS entry point at offset FFF0
rb 65520-$
    jmp 0xF000:start
rb 65535-$
    db 0FFh
