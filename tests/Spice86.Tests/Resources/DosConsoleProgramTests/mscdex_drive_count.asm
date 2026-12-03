; Build: fasm mscdex_drive_count.asm mscdex_drive_count.com
; Queries the MSCDEX CD drive count with INT 2Fh AH=15h AL=00h, writes the count
; (BX) as one byte to standard output with INT 21h AH=40h, then exits. The test
; reads the output byte back and expects the CD drive to still be registered.
use16
org 100h

    mov ah, 15h
    mov al, 0
    int 2Fh
    mov [count], bl
    mov ah, 40h
    mov bx, 1
    mov cx, 1
    mov dx, offset count
    int 21h
    mov ax, 4C00h
    int 21h

count: rb 1
