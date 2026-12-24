; Build: fasm ret_jump_to_call_continuation_shared.asm ../ret_jump_to_call_continuation_shared.bin
use16

; A push and ret used as a jump to the instruction after a call, where the ret is in another method than
; the call. tail is shared by caller and other, so it is a method of its own. leaf, which the call runs,
; never goes to tail: its jump there is never taken, and the generator proves it.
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
    call other
    hlt

caller:
    mov cx, 2
    call leaf
caller_top:
    inc word [0x00]
    dec cx
    jz caller_done
    jmp tail
caller_done:
    ret

other:
    mov cx, 1
    jmp tail

leaf:
    xor ax, ax
    jnz tail                        ; never taken
    inc word [0x02]
    ret

tail:
    push caller_top
    ret                             ; jumps to caller_top

; BIOS entry point at offset FFF0
rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
