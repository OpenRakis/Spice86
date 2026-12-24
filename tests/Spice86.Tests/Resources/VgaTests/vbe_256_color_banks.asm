; vbe_256_color_banks.asm - VBE 1.2 modes 100h (640x400x256) and 101h (640x480x256)
;
; Checks the mode information, then moves the 64 KiB CPU window through the video
; memory with INT 10h AX=4F05h and with the window function that AX=4F01h returns.
; It leaves a picture on the screen: every pixel of bank N has color N+1, and the last
; pixel, drawn by the BIOS, has color 2Ah.
;
; Results (reported via ports 0x999/0x998 for Spice86):
;   Port 0x998: number of the failing test, or the total test count on success
;   Port 0x999: 0x00 on success, 0xFF on failure
;
; Build: fasm vbe_256_color_banks.asm vbe_256_color_banks.com

        use16
        org 100h

        cld
        mov     ax, 0A000h
        mov     es, ax

; Test 1: mode 101h has 640x480 packed pixels of 8 bits, 640 bytes per line
        mov     byte [test_number], 1
        mov     cx, 101h
        call    get_mode_info
        jne     fail
        cmp     word [mode_info + 10h], 640
        jne     fail
        cmp     word [mode_info + 12h], 640
        jne     fail
        cmp     word [mode_info + 14h], 480
        jne     fail
        cmp     byte [mode_info + 19h], 8
        jne     fail
        cmp     byte [mode_info + 1Bh], 4
        jne     fail

; Test 2: the last line of mode 101h is in bank 4 and keeps its own data
        mov     byte [test_number], 2
        mov     bx, 101h
        call    set_mode
        jne     fail
        mov     dx, 4
        call    set_bank
        jne     fail
        mov     byte [es:0AFFFh], 77h
        xor     dx, dx
        call    set_bank
        jne     fail
        cmp     byte [es:0AFFFh], 0
        jne     fail
        mov     ah, 0Dh
        mov     bh, 0
        mov     cx, 639
        mov     dx, 479
        int     10h
        cmp     al, 77h
        jne     fail

; Test 3: a BIOS scroll of the full screen moves and clears lines in all banks
        mov     byte [test_number], 3
        mov     ax, 0601h
        mov     bh, 0
        xor     cx, cx
        mov     dx, 1D4Fh
        int     10h
        mov     dx, 4
        call    set_bank
        cmp     byte [es:87FFh], 77h
        jne     fail
        cmp     byte [es:0AFFFh], 0
        jne     fail
        mov     byte [es:0AFFFh], 77h

; Test 4: a mode set clears all banks and selects bank 0
        mov     byte [test_number], 4
        mov     dx, 4
        call    set_bank
        jne     fail
        mov     bx, 100h
        call    set_mode
        jne     fail
        call    get_bank
        jne     fail
        or      dx, dx
        jnz     fail
        mov     dx, 4
        call    set_bank
        jne     fail
        cmp     byte [es:0AFFFh], 0
        jne     fail

; Test 5: window B and a position after the end of the memory are refused
        mov     byte [test_number], 5
        mov     ax, 4F05h
        mov     bx, 1
        xor     dx, dx
        int     10h
        cmp     ax, 014Fh
        jne     fail
        mov     dx, 8
        call    set_bank
        cmp     ax, 014Fh
        jne     fail
        call    get_bank
        cmp     dx, 4
        jne     fail

; Test 6: the window function moves the window like INT 10h does
        mov     byte [test_number], 6
        mov     cx, 100h
        call    get_mode_info
        jne     fail
        xor     bx, bx
        mov     dx, 2
        call    dword [mode_info + 0Ch]
        call    get_bank
        jne     fail
        cmp     dx, 2
        jne     fail

; Fill the visible banks, then let the BIOS draw the last pixel, in bank 3, from bank 0
        xor     dx, dx
fill_bank:
        call    set_bank
        mov     al, dl
        inc     al
        mov     ah, al
        xor     di, di
        mov     cx, 8000h
        rep     stosw
        inc     dx
        cmp     dx, 4
        jne     fill_bank
        xor     dx, dx
        call    set_bank
        jne     fail
        mov     ax, 0C2Ah
        mov     bh, 0
        mov     cx, 639
        mov     dx, 399
        int     10h

; Test 7: drawing through the BIOS keeps the bank of the program
        mov     byte [test_number], 7
        call    get_bank
        jne     fail
        or      dx, dx
        jnz     fail

        xor     bl, bl
        jmp     report
fail:
        mov     bl, 0FFh
report:
        mov     al, [test_number]
        mov     dx, 998h
        out     dx, al
        mov     al, bl
        inc     dx
        out     dx, al
        mov     ax, 4C00h
        int     21h

; The helpers return with ZF set when the VBE call succeeded.
get_mode_info:
        push    es
        push    ds
        pop     es
        mov     di, mode_info
        mov     ax, 4F01h
        int     10h
        pop     es
        cmp     ax, 004Fh
        ret

set_mode:
        mov     ax, 4F02h
        int     10h
        cmp     ax, 004Fh
        ret

set_bank:
        mov     ax, 4F05h
        xor     bx, bx
        int     10h
        cmp     ax, 004Fh
        ret

get_bank:
        mov     ax, 4F05h
        mov     bx, 0100h
        int     10h
        cmp     ax, 004Fh
        ret

test_number     db 0
mode_info       rb 256
