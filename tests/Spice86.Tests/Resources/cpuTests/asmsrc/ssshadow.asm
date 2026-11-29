; compile it with fasm
; The interrupt shadow of an SS load covers only the next instruction. IRQ 0 and IRQ 1 are
; pending before the run, and masked until the program unmasks them.
;   0:0000 = finished loop passes, 0:0001 = the passes the IRQ 0 handler saw,
;   0:0002 = SP at the entry of the IRQ 1 handler
use16
start:
    xor ax, ax
    mov ss, ax
    mov sp, 0x100
    mov ds, ax
    mov al, 0FFh
    out 21h, al
    mov word [8*4], irq0handler
    mov word [8*4+2], cs
    mov word [9*4], irq1handler
    mov word [9*4+2], cs
    mov word [0], 0
    mov word [2], 0

    ; The loop body is one block with a mov ss. Its sixth pass unmasks IRQ 0, which is taken
    ; before the seventh pass.
    xor dx, dx
    mov bx, 0x100
    mov si, masks
    mov cx, 10
    sti
    nop
passes:
    mov ss, dx
    mov sp, bx
    mov al, [cs:si]
    out 21h, al
    inc si
    inc byte [0]
    dec cx
    jnz passes
    cli

    ; IRQ 1 is taken after the instruction that follows pop ss, on the new stack.
    mov al, 0FDh
    out 21h, al
    mov ax, 0x1000
    push ax
    sti
    pop ss
    mov sp, 0x200
    cli
    hlt

irq0handler:
    push ax
    mov al, [0]
    mov [1], al
    mov al, 20h
    out 20h, al
    pop ax
    iret

irq1handler:
    mov [2], sp
    push ax
    mov al, 20h
    out 20h, al
    pop ax
    iret

masks:
    db 5 dup (0FFh)
    db 5 dup (0FEh)

rb 65520-$
    jmp start
rb 65535-$
    db 0ffh
