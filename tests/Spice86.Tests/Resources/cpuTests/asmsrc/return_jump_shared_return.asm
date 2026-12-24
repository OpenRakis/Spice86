; Build: fasm return_jump_shared_return.asm ../return_jump_shared_return.bin
use16

; One ret that goes to one address in two ways: as the return of the call before that address, and as a
; jump there after the call has returned.
;
; Counters live in low RAM (segment 0). DS = 0 throughout.

start:
    mov ax, 0
    mov ds, ax
    mov ss, ax
    mov sp, 0x100
    mov word [0x00], 0              ; runs of caller_top
    mov word [0x02], 0              ; runs of leaf

    call caller
    mov word [0x04], sp             ; every jump and return left the stack balanced
    hlt

caller:
    mov cx, 3
    call leaf
caller_top:
    inc word [0x00]
    dec cx
    jz caller_done
    push caller_top
    jmp shared_return               ; jumps to caller_top
caller_done:
    ret

leaf:
    inc word [0x02]
    jmp shared_return               ; returns to caller_top

shared_return:
    ret

; BIOS entry point at offset FFF0
rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
