; Build: fasm return_jump_same_function.asm ../return_jump_same_function.bin
use16

; A return used as a jump to the instruction after a call of its own function. The call has already
; returned, so no call expects this return. near_loop uses ret, far_loop retf and interrupt_loop iret.
; recursive has a real return to the instruction after a call of its own function.
;
; Counters live in low RAM (segment 0). DS = 0 throughout.

start:
    mov ax, 0
    mov ds, ax
    mov ss, ax
    mov sp, 0x100
    mov word [0x00], 0              ; runs of near_top
    mov word [0x02], 0              ; runs of far_top
    mov word [0x04], 0              ; runs of interrupt_top
    mov word [0x06], 0              ; returns of the call in recursive
    mov word [0x08], 0              ; runs of the three leaves
    mov word [0x60*4], interrupt_leaf
    mov word [0x60*4+2], cs

    call near_loop
    call far_loop
    call interrupt_loop
    mov cx, 3
    call recursive
    mov word [0x0A], sp             ; every jump and return left the stack balanced
    hlt

near_loop:
    mov cx, 3
    call near_leaf
near_top:
    inc word [0x00]
    dec cx
    jz near_done
    push near_top
    ret                             ; jumps to near_top
near_done:
    ret

near_leaf:
    inc word [0x08]
    ret

far_loop:
    mov cx, 4
    call 0xF000:far_leaf
far_top:
    inc word [0x02]
    dec cx
    jz far_done
    push cs
    push far_top
    retf                            ; jumps to far_top
far_done:
    ret

far_leaf:
    inc word [0x08]
    retf

interrupt_loop:
    mov cx, 5
    int 0x60
interrupt_top:
    inc word [0x04]
    dec cx
    jz interrupt_done
    pushf
    push cs
    push interrupt_top
    iret                            ; jumps to interrupt_top
interrupt_done:
    ret

interrupt_leaf:
    inc word [0x08]
    iret

recursive:
    dec cx
    jz recursive_done
    call recursive
    inc word [0x06]
recursive_done:
    ret

; BIOS entry point at offset FFF0
rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
