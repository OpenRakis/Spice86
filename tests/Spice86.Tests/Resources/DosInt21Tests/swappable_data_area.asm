; Build: nasm -f bin swappable_data_area.asm -o swappable_data_area.com
; INT 21h AX=5D06h returns the emulated DOS Swappable Data Area: DS:SI points at the
; area and CX=DX its size. The check also cross-references the related services
; AH=34h (in-DOS flag address) and AH=62h (current PSP segment), which must agree
; with the area the 5D06 call returns. A failing check reports its number on the
; detail port before failing.
bits 16
org 100h

result_port equ 0999h
detail_port equ 0998h
success equ 00h
failure equ 0FFh

start:
    ; A .COM runs with CS = DS = ES = its PSP segment: the PSP occupies offset 0 of the
    ; entry segment and the program code starts at offset 100h.
    mov ax, cs
    mov [cs:psp_expected], ax

    ; The service clears CF; seed it set so a missed clear is visible.
    stc
    mov ax, 5D06h
    int 21h
    pushf
    pop word [cs:out_flags]
    mov al, 1
    test word [cs:out_flags], 1
    jnz fail_with

    ; CX = DX = the swappable data area size, 1Ah bytes.
    mov al, 2
    cmp cx, 1Ah
    jne fail_with
    mov al, 3
    cmp dx, 1Ah
    jne fail_with

    ; DS:SI points at the area: DS = B2h, SI = 0.
    mov ax, ds
    mov [cs:sda_seg], ax
    mov al, 4
    cmp word [cs:sda_seg], 0B2h
    jne fail_with
    mov al, 5
    test si, si
    jnz fail_with

    ; AH=34h returns ES:BX of the in-DOS flag: ES = the area segment, BX = offset 1.
    mov ah, 34h
    int 21h
    mov al, 6
    mov ax, es
    cmp ax, [cs:sda_seg]
    jne fail_with
    mov al, 7
    cmp bx, 1
    jne fail_with

    ; AH=62h returns the current PSP segment in BX.
    mov ah, 62h
    int 21h
    mov al, 8
    cmp bx, [cs:psp_expected]
    jne fail_with

    ; The area's PSP field at offset 10h holds the same PSP segment. Read it through
    ; the DS:SI the 5D06 call left (DS still points at the area, SI = 0).
    mov al, 9
    mov ax, word [si+10h]
    cmp ax, [cs:psp_expected]
    jne fail_with

    mov al, success
    jmp write_result

fail_with:
    mov dx, detail_port
    out dx, al
    mov al, failure

write_result:
    mov dx, result_port
    out dx, al
    hlt

psp_expected dw 0
sda_seg      dw 0
out_flags    dw 0