; Build: fasm return_jump_in_recursion.asm ../return_jump_in_recursion.bin
use16

; A return used as a jump to the instruction after a recursive call, while an outer run of the function
; still waits for its own call to return there. The return address is the one the outer call expects, but
; the stack still holds the frame of the inner run. In recursive the inner run jumps itself, in
; recursive_helper a function that it calls jumps.
;
; Counters live in low RAM (segment 0). DS = 0 throughout.

start:
    mov ax, 0
    mov ds, ax
    mov ss, ax
    mov sp, 0x100
    mov word [0x00], 0              ; runs of recursive_top
    mov word [0x02], 0              ; whether the jump in recursive ran
    mov word [0x04], 0              ; runs of helper_top
    mov word [0x06], 0              ; whether the jump in helper ran
    mov word [0x08], 0              ; returns to the call of helper

    mov cx, 3
    call recursive
    mov cx, 3
    call recursive_helper
    mov word [0x0A], sp             ; every jump and return left the stack balanced
    hlt

recursive:
    dec cx
    jz recursive_done
    call recursive
recursive_top:
    inc word [0x00]
    cmp word [0x02], 0
    jne recursive_done
    mov word [0x02], 1
    push recursive_top
    ret                             ; jumps to recursive_top
recursive_done:
    ret

recursive_helper:
    dec cx
    jz recursive_helper_done
    call recursive_helper
helper_top:
    inc word [0x04]
    cmp word [0x06], 0
    jne recursive_helper_done
    mov word [0x06], 1
    call helper
    inc word [0x08]
recursive_helper_done:
    ret

helper:
    push helper_top
    ret                             ; jumps to helper_top

; BIOS entry point at offset FFF0
rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
