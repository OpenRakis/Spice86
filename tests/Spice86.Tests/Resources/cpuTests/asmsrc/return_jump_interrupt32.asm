; Build: fasm return_jump_interrupt32.asm ../return_jump_interrupt32.bin
use16

; An iretd used as a jump to the instruction after a call that has already returned. Its frame is three
; dwords: EIP, CS and EFLAGS.
;
; Counters live in low RAM (segment 0). DS = 0 throughout.

start:
    mov ax, 0
    mov ds, ax
    mov ss, ax
    mov sp, 0x100
    mov word [0x00], 0              ; runs of loop_top
    mov word [0x02], 0              ; runs of leaf

    call interrupt32_loop
    mov word [0x04], sp             ; every jump and return left the stack balanced
    hlt

interrupt32_loop:
    mov cx, 3
    call leaf
loop_top:
    inc word [0x00]
    dec cx
    jz loop_done
    pushfd
    push dword 0xF000
    push dword loop_top
    iretd                           ; jumps to loop_top
loop_done:
    ret

leaf:
    inc word [0x02]
    ret

; BIOS entry point at offset FFF0
rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
