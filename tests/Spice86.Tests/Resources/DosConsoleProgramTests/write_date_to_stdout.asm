; Build: fasm write_date_to_stdout.asm write_date_to_stdout.com
; Reads the DOS date with INT 21h AH=2Ah, writes the raw result bytes to standard output
; with INT 21h AH=40h, then exits. Byte layout: year little-endian low, year high,
; day, month, day of week. The test reads the output file bytes back and compares them
; with the date its scenario set.
use16
org 100h

    mov ah, 2Ah
    int 21h
    mov [result_buffer], cx
    mov [result_buffer+2], dx
    mov [result_buffer+4], al
    mov bx, 1                  ; handle 1 = stdout
    mov dx, result_buffer
    mov cx, 5
    mov ah, 40h                ; write to file or device
    int 21h
    mov ax, 4C00h
    int 21h

result_buffer: rb 8
