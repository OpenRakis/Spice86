; Build: fasm write_time_to_stdout.asm write_time_to_stdout.com
; Reads the DOS time with INT 21h AH=2Ch, writes the raw result bytes to standard output
; with INT 21h AH=40h, then exits. Byte layout: minute, hour, hundredths, second.
; The test reads the output file bytes back and compares them with the time its scenario set.
use16
org 100h

    mov ah, 2Ch
    int 21h
    mov [result_buffer], cx
    mov [result_buffer+2], dx
    mov bx, 1                  ; handle 1 = stdout
    mov dx, result_buffer
    mov cx, 4
    mov ah, 40h                ; write to file or device
    int 21h
    mov ax, 4C00h
    int 21h

result_buffer: rb 8
