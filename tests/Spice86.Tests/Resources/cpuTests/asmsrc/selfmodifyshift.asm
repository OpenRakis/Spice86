; Build: fasm selfmodifyshift.asm ../selfmodifyshift.bin
use16
start:
    xor ax,ax
    mov ss,ax
    mov sp,12
    mov cx,3
again:
    mov ax,2001h
shift_ax:
    shl ax,2
    pushf
    pop dx
    and dx,0081h ; Keep only CF and SF.
    push dx
    push ax
    dec cx
    jz done
    xor byte [cs:shift_ax+2],1 ; Toggle the immediate between 2 and 3.
    jmp again
done:
    hlt

; BIOS entry point at offset FFF0h
rb 65520-$
jmp start
rb 65535-$
db 0ffh
