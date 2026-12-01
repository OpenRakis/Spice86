; vga_phase_lock.asm - phase-lock guard for VGA status clock jitter
;
; Programs PIT channel 0 close to the VGA frame period, then lets the IRQ0
; handler sample input status port 0x3DA. Without clock jitter the samples
; stay just before vertical retrace and the main sti/nop/cli loop never sees
; the flag. With jitter, one sample eventually lands inside vertical retrace.
;
; Port 0x999: 0x00 when the flag was set, 0x01 when the lock held for
; LOCK_IRQ_LIMIT IRQs, 0xFF is reserved for setup failure.
; Port 0x998: raw status byte sampled by each IRQ, for diagnosis.
;
; Assemble: fasm vga_phase_lock.asm vga_phase_lock.com

use16
org 100h

STATUS_PORT  equ 0x3DA
CRTC_INDEX   equ 0x3D4
CRTC_DATA    equ 0x3D5
PIT_CHANNEL0 equ 0x40
PIT_CHANNEL2 equ 0x42
PIT_CONTROL  equ 0x43
PPI_PORT_B   equ 0x61
PIC_EOI      equ 0x20
RESULT_PORT  equ 0x999
DETAILS_PORT equ 0x998

; Vertical total 451 gives 453 scanlines. At the test's 1193182 instructions
; per second the frame is 17176.058 instructions, almost exactly the channel 0
; divisor below. The phase therefore drifts backwards by only 0.058
; instructions per IRQ without jitter.
PIT0_DIVISOR_LOW  equ 0x18
PIT0_DIVISOR_HIGH equ 0x43

; PIT channel 2 is the calibration timer. Its output is visible in port 0x61
; bit 5, so the long wait is measured in emulated time instead of instruction
; count. The exact low byte is tuned so channel 0 starts just before vertical
; retrace.
PIT2_DIVISOR_LOW  equ 0x88
PIT2_DIVISOR_HIGH equ 0x41

; IRQ count after which an unbroken phase lock is the result.
LOCK_IRQ_LIMIT equ 50

start:
    cli
    push cs
    pop ds

    ; Route IRQ0 (INT 8) to the sampler.
    xor ax, ax
    mov es, ax
    mov word [es:0x08 * 4], irq0_handler
    mov [es:0x08 * 4 + 2], cs

    ; Make the frame length almost an integer number of PIT ticks.
    mov dx, CRTC_INDEX
    mov al, 0x06
    out dx, al
    inc dx
    mov al, 0xC3
    out dx, al

    ; Enable the channel 2 gate and silence the speaker.
    mov dx, PPI_PORT_B
    in al, dx
    and al, 0xFC
    or al, 0x01
    out dx, al

    ; Prepare channel 2 as a mode-0 one-shot. It starts on the high-byte write
    ; after a fresh vertical-retrace start is observed.
    mov al, 0xB0
    out PIT_CONTROL, al
    mov al, PIT2_DIVISOR_LOW
    out PIT_CHANNEL2, al

    mov dx, STATUS_PORT
.wait_outside_retrace:
    in al, dx
    test al, 0x08
    jnz .wait_outside_retrace
.wait_retrace_start:
    in al, dx
    test al, 0x08
    jz .wait_retrace_start

    mov al, PIT2_DIVISOR_HIGH
    out PIT_CHANNEL2, al

    ; Prepare channel 0 while the calibration timer runs. It starts on the
    ; high-byte write after the channel 2 output rises.
    mov al, 0x36
    out PIT_CONTROL, al
    mov al, PIT0_DIVISOR_LOW
    out PIT_CHANNEL0, al

    mov dx, PPI_PORT_B
.wait_calibration:
    in al, dx
    test al, 0x20
    jz .wait_calibration

    mov al, PIT0_DIVISOR_HIGH
    out PIT_CHANNEL0, al

.wait_for_retrace:
    sti
    nop
    cli
    test byte [flag], 0xFF
    jnz .retrace_sampled
    cmp word [irq_count], LOCK_IRQ_LIMIT
    jb .wait_for_retrace
    mov al, 0x01
    jmp .write_result
.retrace_sampled:
    xor al, al
.write_result:
    mov dx, RESULT_PORT
    out dx, al
    hlt

irq0_handler:
    push ax
    push dx
    mov dx, STATUS_PORT
    in al, dx

    ; Keep the raw sample visible to the test harness for tuning and diagnosis.
    mov dx, DETAILS_PORT
    out dx, al

    inc word [cs:irq_count]
    test al, 0x08
    jz .no_retrace
    mov byte [cs:flag], 1
.no_retrace:
    mov al, 0x20
    out PIC_EOI, al
    pop dx
    pop ax
    iret

flag db 0
irq_count dw 0
