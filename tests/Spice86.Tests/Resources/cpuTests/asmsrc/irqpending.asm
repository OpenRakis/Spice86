; compile it with fasm
; Two hardware interrupts in a row. The handler of IRQ 0 and IRQ 1 stores the pass counter of
; countpasses (0:0000) in a table at 0:0010 and counts the interrupts taken at 0:0001.
use16
start:
    mov ax, 0
    mov ss, ax
    mov sp, 0x100
    mov ds, ax
    mov word [8*4], inthandler
    mov word [8*4+2], cs
    mov word [9*4], inthandler
    mov word [9*4+2], cs
    mov byte [0], 0
    mov byte [1], 0
    ; unmask all IRQs
    mov al, 0
    out 21h, al

    ; popf enables interrupts for one instruction boundary only. popf has no interrupt shadow, so
    ; both IRQs pending at that boundary are taken before cli: the second one right after the
    ; handler of the first one returns.
    pushf
    pop ax
    or ah, 2
    push ax
    popf
    cli
    mov al, [1]
    mov [2], al          ; expect 2

    sti
    call countpasses
    cli
    hlt

countpasses:
    mov cx, 10
passloop:
    inc byte [0]
    loop passloop
    ret

inthandler:
    push ax
    push bx
    mov bl, [1]
    mov bh, 0
    mov al, [0]
    mov [bx+10h], al
    inc byte [1]
    mov al, 20h
    out 20h, al
    pop bx
    pop ax
    iret

rb 65520-$
    jmp start
rb 65535-$
    db 0ffh
