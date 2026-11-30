; sb_probe.asm - records what a Sound Blaster at 220h, IRQ 7, DMA 1 answers on its ports
;
; The program uses only the hardware ports and writes every answer to RESULT.BIN, so the same binary
; can record its answers in any emulator. Other emulators are used only as black boxes.
; Each record is: section byte, length byte, data. A DSP read that times out gives TIMEOUT_BYTE.
;
; To assemble: nasm -f bin -o sb_probe.com sb_probe.asm

[bits 16]
[org 0x100]

DSP_RESET    equ 0x226
DSP_READ     equ 0x22A
DSP_WRITE    equ 0x22C
DSP_STATUS   equ 0x22E
DSP_ACK16    equ 0x22F
MIXER_INDEX  equ 0x224
MIXER_DATA   equ 0x225
TIMEOUT_BYTE equ 0xEE

start:
    cld
    cli
    in al, 0x21             ; keep IRQ 7 masked: the probe polls the mixer and the DMA controller
    mov [old_mask], al
    or al, 0x80
    out 0x21, al
    sti
    mov di, results

    ; --- 01: reset answer, version, inverted identification byte, test register
    call reset_dsp
    mov al, 0x01
    call begin_record
    call dsp_read
    stosb
    mov al, 0xE1
    call dsp_write
    call dsp_read
    stosb
    call dsp_read
    stosb
    mov al, 0xE0
    call dsp_write
    mov al, 0x35
    call dsp_write
    call dsp_read
    stosb
    mov al, 0xE4
    call dsp_write
    mov al, 0x5A
    call dsp_write
    mov al, 0xE8
    call dsp_write
    call dsp_read
    stosb
    call end_record

    ; --- 02: all the bytes of the copyright string (E3h)
    mov al, 0x02
    call begin_record
    mov al, 0xE3
    call dsp_write
    mov bp, 60
.copyright:
    call dsp_read
    cmp al, TIMEOUT_BYTE
    je .copyright_end
    stosb
    dec bp
    jnz .copyright
.copyright_end:
    call end_record

    ; --- 03: DMA identification (E2h) of four values
    mov al, 0x03
    call begin_record
    call reset_dsp
    call dsp_read
    mov si, e2_values
    mov bp, 4
.e2:
    mov byte [dma_byte], 0x99
    mov ax, dma_byte
    mov cx, 0
    mov bl, 0x45            ; channel 1, single mode, write to memory
    call program_dma1
    mov al, 0xE2
    call dsp_write
    lodsb
    call dsp_write
    call short_delay
    mov al, [dma_byte]
    stosb
    dec bp
    jnz .e2
    call end_record

    ; --- 04: mixer registers, written with one value and read back
    mov al, 0x04
    call begin_record
    mov si, mixer_registers
.mixer:
    lodsb
    cmp al, 0xFF
    je .mixer_end
    mov dx, MIXER_INDEX
    out dx, al
    mov dx, MIXER_DATA
    lodsb
    out dx, al
    in al, dx
    stosb
    jmp .mixer
.mixer_end:
    mov dx, MIXER_INDEX     ; back to the defaults
    xor al, al
    out dx, al
    mov dx, MIXER_DATA
    out dx, al
    mov dx, MIXER_INDEX
    mov al, 0x0E
    out dx, al
    mov dx, MIXER_DATA
    xor al, al
    out dx, al
    call end_record

    ; --- 05: single-cycle 8-bit playback of 512 bytes at 20000 Hz (20 frames per ms):
    ;         DMA count low, DMA count high, terminal count bit
    mov al, 0x05
    call begin_record
    call reset_dsp
    call dsp_read
    mov al, 0xD1
    call dsp_write
    in al, 0x08             ; clear the terminal count bits
    mov ax, play_buffer
    mov cx, 511
    mov bl, 0x49            ; channel 1, single mode, read from memory
    call program_dma1
    mov al, 0x40
    call dsp_write
    mov al, 206
    call dsp_write
    mov al, 0x14
    call dsp_write
    mov al, 0xFF
    call dsp_write
    mov al, 0x01
    call dsp_write
    mov cx, 4               ; more than 100 ms
    call wait_ticks
    in al, 0x08
    and al, 0x02
    mov ah, al
    out 0x0C, al
    in al, 0x03
    stosb
    in al, 0x03
    stosb
    mov al, ah
    stosb
    mov dx, DSP_STATUS
    in al, dx
    call end_record

    ; --- 06: BIOS ticks of a single-cycle block of 10000 bytes at 10000 Hz (one second, about 18 ticks),
    ;         polled on the DMA terminal count
    mov al, 0x06
    call begin_record
    in al, 0x08
    mov ax, play_buffer
    mov cx, 9999
    mov bl, 0x49
    call program_dma1
    mov al, 0x40
    call dsp_write
    mov al, 156
    call dsp_write
    call sync_tick
    mov al, 0x14
    call dsp_write
    mov al, 0x0F
    call dsp_write
    mov al, 0x27
    call dsp_write
    call measure_terminal_count
    stosb
    mov dx, DSP_STATUS
    in al, dx
    call end_record

    ; --- save
    mov byte [di], 0
    mov ah, 0x3C
    xor cx, cx
    mov dx, file_name
    int 0x21
    jc .exit
    mov bx, ax
    mov ah, 0x40
    mov dx, results
    mov cx, di
    sub cx, results
    int 0x21
    mov ah, 0x3E
    int 0x21
.exit:
    call reset_dsp
    mov al, [old_mask]
    out 0x21, al
    mov ax, 0x4C00
    int 0x21

; AL = section. The length byte is written by end_record.
begin_record:
    stosb
    mov [record_start], di
    inc di
    ret

end_record:
    mov bx, [record_start]
    mov ax, di
    sub ax, bx
    dec ax
    mov [bx], al
    ret

reset_dsp:
    mov dx, DSP_RESET
    mov al, 1
    out dx, al
    call short_delay
    xor al, al
    out dx, al
    call short_delay
    ret

; AL = value. Keeps AX.
dsp_write:
    push ax
    push cx
    push dx
    mov ah, al
    mov dx, DSP_WRITE
    xor cx, cx
.busy:
    in al, dx
    test al, 0x80
    jz .ready
    loop .busy
.ready:
    mov al, ah
    out dx, al
    pop dx
    pop cx
    pop ax
    ret

; Returns AL = the value, or TIMEOUT_BYTE
dsp_read:
    push cx
    push dx
    mov dx, DSP_STATUS
    mov cx, 2000
.wait:
    in al, dx
    test al, 0x80
    jnz .ready
    loop .wait
    mov al, TIMEOUT_BYTE
    jmp .done
.ready:
    mov dx, DSP_READ
    in al, dx
.done:
    pop dx
    pop cx
    ret

short_delay:
    push ax
    push cx
    mov cx, 600
.next:
    in al, 0x61
    loop .next
    pop cx
    pop ax
    ret

; AX = offset of the buffer in DS, CX = count - 1, BL = mode
program_dma1:
    push ax
    push cx
    push dx
    push bx
    mov dx, ax
    mov al, 0x05
    out 0x0A, al
    out 0x0C, al
    mov al, bl
    out 0x0B, al
    mov ax, ds
    mov bx, ax
    shl ax, 1
    shl ax, 1
    shl ax, 1
    shl ax, 1
    push cx
    mov cl, 12
    shr bx, cl
    pop cx
    add ax, dx
    adc bx, 0
    out 0x02, al
    mov al, ah
    out 0x02, al
    mov al, bl
    out 0x83, al
    mov al, cl
    out 0x03, al
    mov al, ch
    out 0x03, al
    mov al, 0x01
    out 0x0A, al
    pop bx
    pop dx
    pop cx
    pop ax
    ret

; Waits until the BIOS tick changes and returns the new tick in BX
sync_tick:
    push es
    mov ax, 0x40
    mov es, ax
    mov bx, [es:0x6C]
.same:
    cmp bx, [es:0x6C]
    je .same
    mov bx, [es:0x6C]
    mov [first_tick], bx
    pop es
    ret

; CX = number of ticks
wait_ticks:
    call sync_tick
    loop wait_ticks
    ret

; Returns AL = ticks from sync_tick to the terminal count of channel 1, at most 60
measure_terminal_count:
    push es
    mov ax, 0x40
    mov es, ax
.next:
    in al, 0x08
    test al, 0x02
    jnz .done
    mov ax, [es:0x6C]
    sub ax, [first_tick]
    cmp ax, 60
    jb .next
.done:
    mov ax, [es:0x6C]
    sub ax, [first_tick]
    pop es
    ret

e2_values       db 0x00, 0x55, 0xAA, 0xFF
; register, value
mixer_registers db 0x04, 0x95, 0x22, 0x73, 0x26, 0xC4, 0x28, 0x5A, 0x2E, 0x3C
                db 0x0A, 0x05, 0x0E, 0x02, 0x0E, 0x20, 0x02, 0x0B, 0x06, 0x07
                db 0x08, 0x0D, 0x30, 0xA8, 0x31, 0x58, 0x32, 0xF8, 0x33, 0x08
                db 0x34, 0x80, 0x35, 0x78, 0x36, 0xC0, 0x37, 0x30, 0x3A, 0x98
                db 0xFF
file_name       db 'RESULT.BIN', 0
old_mask        db 0
first_tick      dw 0
record_start    dw 0
dma_byte        db 0

section .bss
results         resb 512
play_buffer     resb 10000
