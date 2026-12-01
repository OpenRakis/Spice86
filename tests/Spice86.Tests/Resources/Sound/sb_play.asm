; sb_play.asm - plays 1024 bytes of pseudo-random data at 8000 Hz on a Sound Blaster at 220h, DMA 1
;
; The first character of the command line selects the format:
;   8 = 8-bit PCM (14h), 4, 3, 2 = ADPCM with a reference byte (75h, 77h, 17h)
; DOSBox-X, run as a black box, made the reference recordings of this program:
;   DX-CAPTURE /A SB_PLAY.COM 4
;
; To assemble: nasm -f bin -o sb_play.com sb_play.asm

[bits 16]
[org 0x100]

start:
    cld
    in al, 0x21
    mov [old_mask], al
    or al, 0x80
    out 0x21, al

    ; each byte of a 16-bit LFSR (polynomial B400h, seed ACE1h) is repeated four times
    mov di, play_buffer
    mov cx, 256
    mov ax, 0xACE1
.fill:
    mov bx, ax
    mov ah, al
    stosw
    stosw
    mov ax, bx
    shr ax, 1
    jnc .no_feedback
    xor ax, 0xB400
.no_feedback:
    loop .fill

    ; which DSP command
    mov si, formats
.find:
    lodsw
    cmp al, [0x82]
    je .found
    cmp al, 0
    jne .find
.found:
    mov [command], ah

    mov dx, 0x226
    mov al, 1
    out dx, al
    call short_delay
    xor al, al
    out dx, al
    call short_delay
    mov dx, 0x22A
    in al, dx
    mov al, 0xD1            ; speaker on
    call dsp_write
    mov al, 0xD8            ; read the speaker status
    call dsp_write
    call short_delay
    mov dx, 0x22A
    in al, dx
    mov cx, 8
    call wait_ticks

    in al, 0x08
    mov al, 0x05
    out 0x0A, al
    out 0x0C, al
    mov al, 0x49
    out 0x0B, al
    mov ax, ds
    mov bx, ax
    mov cl, 4
    shl ax, cl
    mov cl, 12
    shr bx, cl
    add ax, play_buffer
    adc bx, 0
    out 0x02, al
    mov al, ah
    out 0x02, al
    mov al, bl
    out 0x83, al
    mov al, 0xFF
    out 0x03, al
    mov al, 0x03
    out 0x03, al
    mov al, 0x01
    out 0x0A, al

    mov al, 0x40
    call dsp_write
    mov al, 131
    call dsp_write
    mov al, [command]
    call dsp_write
    mov al, 0xFF
    call dsp_write
    mov al, 0x03
    call dsp_write

    mov cx, 16              ; 0.9 s, the longest block lasts 0.5 s
    call wait_ticks
    mov dx, 0x22E
    in al, dx
    mov al, [old_mask]
    out 0x21, al
    mov ax, 0x4C00
    int 0x21

dsp_write:
    push ax
    mov ah, al
    mov dx, 0x22C
    mov cx, 0xFFFF
.busy:
    in al, dx
    test al, 0x80
    jz .ready
    loop .busy
.ready:
    mov al, ah
    out dx, al
    pop ax
    ret

short_delay:
    push ax
    mov cx, 600
.next:
    in al, 0x61
    loop .next
    pop ax
    ret

wait_ticks:
    push es
    mov ax, 0x40
    mov es, ax
.next:
    mov bx, [es:0x6C]
.same:
    cmp bx, [es:0x6C]
    je .same
    loop .next
    pop es
    ret

; format character, DSP command
formats         db '8', 0x14, '4', 0x75, '3', 0x77, '2', 0x17, 0, 0x14
old_mask        db 0
command         db 0

section .bss
play_buffer     resb 1024
