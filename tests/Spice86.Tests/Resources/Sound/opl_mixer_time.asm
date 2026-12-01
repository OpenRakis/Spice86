; opl_mixer_time.asm - OPL mixer-thread clock isolation test
;
; Keys a note on channel 0, polls the OPL timer status and retoggles the key
; for long enough in host time for the mixer thread to render many blocks.
; The reported result is fixed: the machine test compares the final machine
; state of two runs instead of a timing-dependent count.
;
; Port 0x999: 0x00 when the program completed, 0xFF when the status stayed dirty.
;
; Assemble: fasm opl_mixer_time.asm opl_mixer_time.com

use16
org 100h

OPL_ADDR    equ 0x388
OPL_DATA    equ 0x389
RESULT_PORT equ 0x999
ITERATIONS  equ 20000

start:
    ; Reset both timer flags.
    mov al, 0x04
    mov ah, 0x60
    call opl_write
    mov al, 0x04
    mov ah, 0x80
    call opl_write

    ; The status must be clear before the measurement.
    mov dx, OPL_ADDR
    in al, dx
    test al, 0xE0
    jnz .failure

    ; Program a simple audible tone on melodic channel 0.
    mov al, 0x20
    mov ah, 0x01
    call opl_write
    mov al, 0x23
    mov ah, 0x01
    call opl_write
    mov al, 0x40
    mov ah, 0x10
    call opl_write
    mov al, 0x43
    mov ah, 0x00
    call opl_write
    mov al, 0x60
    mov ah, 0xF0
    call opl_write
    mov al, 0x63
    mov ah, 0xF0
    call opl_write
    mov al, 0x80
    mov ah, 0x77
    call opl_write
    mov al, 0x83
    mov ah, 0x77
    call opl_write
    mov al, 0xA0
    mov ah, 0x98
    call opl_write
    mov al, 0xB0
    mov ah, 0x31
    call opl_write

    ; Poll the timer status without branching on it. Every 4096 iterations,
    ; drop and raise the key bit so the emulation thread keeps writing OPL
    ; registers while the mixer thread renders the note.
    mov cx, ITERATIONS
.poll_loop:
    mov dx, OPL_ADDR
    in al, dx
    test cx, 0x0FFF
    jnz .no_key_toggle
    mov al, 0xB0
    mov ah, 0x11
    call opl_write
    mov al, 0xB0
    mov ah, 0x31
    call opl_write
.no_key_toggle:
    loop .poll_loop

    ; Key off, then report a fixed success byte.
    mov al, 0xB0
    mov ah, 0x11
    call opl_write
    mov dx, RESULT_PORT
    xor al, al
    out dx, al
    int 0x20

.failure:
    mov dx, RESULT_PORT
    mov al, 0xFF
    out dx, al
    int 0x20

; AL is the register index, AH the value. Uses DX only.
opl_write:
    mov dx, OPL_ADDR
    out dx, al
    inc dx
    xchg al, ah
    out dx, al
    xchg al, ah
    ret
