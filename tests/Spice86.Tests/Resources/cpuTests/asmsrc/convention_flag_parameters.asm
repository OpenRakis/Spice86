; compile it with fasm
; Two routines take the caller's CF as a flag parameter.
; pass_fn does not read CF itself. It calls add_fn, which adds CF to AX, so it only
; passes its flag parameter on.
; clear_fn clears CF when CX is not 0 and then reads it twice, so its flag parameter
; is also assigned.
; Each routine runs with CF=1 and CF=0, clear_fn also with CX=1 and CF=1.
; The results are at 2000:0200-0207.
use16
start:
    mov ax, 2000h
    mov ds, ax
    mov ss, ax
    mov sp, 1000h
    xor bx, bx

    mov ax, 10h
    stc
    call pass_fn
    mov [0200h], ax

    mov ax, 10h
    clc
    call pass_fn
    mov [0202h], ax

    mov cx, 0
    stc
    call clear_fn
    mov [0204h], al
    mov [0205h], dl

    mov cx, 0
    clc
    call clear_fn
    mov [0206h], al

    mov cx, 1
    stc
    call clear_fn
    mov [0207h], al
    hlt

pass_fn:
    mov [0210h], bx
    call add_fn
    ret

add_fn:
    adc ax, 0
    ret

clear_fn:
    jcxz read_flag
    clc
read_flag:
    setc al
    setc dl
    xor bx, bx
    ret

; BIOS entry point at offset FFF0
rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
