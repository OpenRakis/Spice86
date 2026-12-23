; Build: fasm ret_jump_to_call_continuation.asm ../ret_jump_to_call_continuation.bin
use16

; A push and ret used as a jump to the instruction after a call. The call has already returned there, so
; the ret is not its return. In same_method the ret is in the method of the call. recursive has a real
; return to the instruction after a call of its own method.
;
; Counters live in low RAM (segment 0). DS = 0 throughout.

start:
    mov ax, 0
    mov ds, ax
    mov ss, ax
    mov sp, 0x100
    mov word [0x00], 0              ; runs of same_top
    mov word [0x02], 0              ; runs of leaf
    mov word [0x04], 0              ; returns of the call in recursive

    call same_method
    mov cx, 2
    call recursive
    hlt

same_method:
    mov cx, 3
    call leaf
same_top:
    inc word [0x00]
    dec cx
    jz same_done
    push same_top
    ret                             ; jumps to same_top
same_done:
    ret

leaf:
    inc word [0x02]
    ret

recursive:
    dec cx
    jz recursive_done
    call recursive
    inc word [0x04]
recursive_done:
    ret

; BIOS entry point at offset FFF0
rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
