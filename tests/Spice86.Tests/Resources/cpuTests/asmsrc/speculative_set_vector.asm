; compile it with fasm
; Handler-installation discovery fixture: the program installs an IRQ0 (int 8h)
; handler through int 21h AH=25h. The watched IVT cell discovers the handler,
; and because vector 8 is hardware-invocable its entry becomes a generation root
; and a (vector, handler) installation pair is recorded so the generated
; HardwareInterruptFunction dispatches to it.
;
;   positive: irq0_handler lives in the image; on the unobserved run the PIT is
;       programmed, the IRQ fires and the handler writes the marker.
;   positive RAM twin: int 9h installed at 3000:0100, RAM the program fills
;       with a single iret - discovery decodes it like any other install,
;       whether the bytes belong to a loaded image or not.
;
; Selector byte at physical [0x9000]: 0 = discovery run (no PIT),
;   1 = unobserved run (PIT fires IRQ0).
; DS = SS = 2000h; result word at DS:0x40 (physical 0x20040).

use16

start:
    mov ax, 2000h
    mov ds, ax
    mov ss, ax
    mov sp, 1000h

    ; mask every IRQ until the unobserved arm deliberately unmasks IRQ0
    cli
    mov al, 0FFh
    out 21h, al

    ; install the IRQ0 handler: int 21h AH=25h takes DS:DX
    push ds
    mov ax, cs
    mov ds, ax
    mov dx, irq0_handler
    mov ax, 2508h
    int 21h
    ; RAM twin body, written BEFORE the install: a single iret at 3000:0100.
    mov ax, 3000h
    mov es, ax
    mov byte [es:0100h], 0CFh
    ; positive RAM install: int 9h -> 3000:0100
    mov dx, 0100h
    mov ax, 3000h
    mov ds, ax
    mov ax, 2509h
    int 21h
    pop ds

    ; expose the handler offset for the engine assertions
    xor ax, ax
    mov es, ax
    mov word [es:9004h], irq0_handler

    ; selector byte lives at physical 0x9000
    mov al, [es:9000h]
    test al, al
    jz done                          ; discovery run: never program the PIT
    mov byte [0x42], 77h             ; sentinel: the unobserved arm was taken
    ; unmask IRQ0 and enable interrupts before arming the PIT one-shot
    mov al, 11111110b
    out 21h, al
    sti
; PIT channel 0, mode 3, about 7 ms. The handler re-masks every IRQ on its
; first run, so a repeating mode cannot deliver a second IRQ0.
    mov al, 00110110b
    out 43h, al
    mov al, 51h
    out 40h, al
    mov al, 22h
    out 40h, al
wait_tick:
    cmp word [0x40], 0
    je wait_tick
done:
    cli
    mov al, 0FFh
    out 21h, al                     ; mask every IRQ: no more deliveries
    mov word [ss:600h], sp
    mov word [ss:602h], ss
    ; The emulated and generated runs push their interrupt frames at slightly
    ; different stack depths; scrub the tail so the final-state comparison is
    ; not sensitive to that residue.
    push ss
    pop es
    mov di, 0F00h
    mov cx, 80h
    xor ax, ax
scrub:
    stosw
    loop scrub
    hlt

irq0_handler:
    mov word [0x40], 5AA5h
    mov al, 0FFh
    out 21h, al                      ; no second IRQ0: later deliveries would race
    mov al, 20h
    out 20h, al
    iret

rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
