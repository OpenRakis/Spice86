; input_timer_keys.asm - input recording test target
;
; Hooks int 8 (timer tick) and int 9 (keyboard IRQ). The timer handler counts ticks.
; The keyboard handler reads the scancode from port 60h and stores it, with the low byte
; of the tick count, in a table. The main loop waits for 3 keys, copies the table and the
; tick count to a result area at 0x500, then halts.
;
; The final memory depends on which scancodes arrived and on the timer tick each one
; arrived at, so it changes when the input timing changes.
;
; compile it with fasm: fasm input_timer_keys.asm ../input_timer_keys.bin
use16
start:
mov ax, 900h
mov ss, ax
mov sp, 0xfffe
; setup int 8 handler (timer tick)
mov word [8*4], timerhandler
mov word [8*4+2], cs
; setup int 9 handler (keyboard IRQ)
mov word [9*4], keyhandler
mov word [9*4+2], cs
; setup PIT8254 frequency, as in externalint
mov al, 00110110b
out 43h, al
mov al, 51h
out 40h, al
mov al, 22h
out 40h, al
; unmask all interrupts
mov al, 0
out 21h, al
sti
; wait for 3 keys
waitloop:
cmp byte [cs:keycount], 3
jb waitloop
; copy the key table (6 bytes) and the tick count to the result area at 0x500
mov ax, 0
mov es, ax
mov di, 500h
mov si, keytable
mov cx, 6
copyloop:
mov al, [cs:si]
mov [es:di], al
inc si
inc di
loop copyloop
mov ax, [cs:ticks]
mov [es:di], ax
hlt

timerhandler:
inc word [cs:ticks]
mov al, 20h
out 20h, al
iret

keyhandler:
push ax
push bx
in al, 60h
mov bl, [cs:keycount]
xor bh, bh
shl bx, 1
mov [cs:keytable+bx], al
mov ax, [cs:ticks]
mov [cs:keytable+bx+1], al
inc byte [cs:keycount]
mov al, 20h
out 20h, al
pop bx
pop ax
iret

ticks dw 0
keycount db 0
keytable rb 6

; bios entry point at offset fff0
rb 65520-$
jmp start
rb 65535-$
