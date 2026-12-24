; Build: fasm return_jump_top_level.asm ../return_jump_top_level.bin
use16

; A return used as a jump to the instruction after a finished call, in the code that starts the program.
; No call is open when the ret runs.
;
; Counters live in low RAM (segment 0). DS = 0 throughout.

start:
    mov ax, 0
    mov ds, ax
    mov ss, ax
    mov sp, 0x100
    mov word [0x00], 0              ; runs of start_top
    mov word [0x02], 0              ; runs of leaf

    mov cx, 3
    call leaf
start_top:
    inc word [0x00]
    dec cx
    jz start_done
    push start_top
    ret                             ; jumps to start_top
start_done:
    mov word [0x04], sp             ; every jump and return left the stack balanced
    hlt

leaf:
    inc word [0x02]
    ret

; BIOS entry point at offset FFF0
rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
