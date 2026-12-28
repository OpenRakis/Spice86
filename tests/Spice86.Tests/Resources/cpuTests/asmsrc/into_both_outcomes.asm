; compile with fasm
; The same into runs with OF set (interrupt 4) and with OF clear (it goes on),
; so the instruction after it is reached by the return of the interrupt and by
; the fallthrough.
; DS = SS = 2000h, ES = 0. Results: 40h = runs of the counting handler,
; 42h-4Bh = one count or value per section, 56h and 57h = inputs of the
; sections with one outcome (always 0 here; a test seeds them to take the other one).
use16

start:
    cli
    mov ax, 2000h
    mov ds, ax
    mov ss, ax
    mov sp, 1000h
    xor ax, ax
    mov es, ax
    mov word [es:4*4], count_handler
    mov [es:4*4+2], cs
; section 1: overflow first, then clear; the method returns right after the into
    mov al, 7Fh
    call overflow_first
    mov [42h], al
    mov al, 0
    call overflow_first
    mov [43h], al
; section 2: clear first, then overflow, with code after the into
    mov al, 0
    call clear_first
    mov al, 7Fh
    call clear_first
; section 3: both outcomes in one run of a loop
    call into_loop
; section 4: one outcome each
    call only_clear
    call only_overflow
; section 5: the handler returns past the instruction after the into
    mov word [es:4*4], skip_handler
    mov al, 7Fh
    call skipping
    mov al, 0
    call skipping
; section 6: the same div faults twice, and its handler runs an into that interrupts, then goes on
    mov word [es:4*4], count_handler
    mov word [es:0*4], div_handler
    mov [es:0*4+2], cs
    call dividing
    call dividing
; section 7: two handlers, and the method goes on with a return to a pushed address
    mov al, 7Fh
    call into_then_pushed_return
    mov word [es:4*4], other_handler
    mov al, 7Fh
    call into_then_pushed_return
    mov al, 0
    call into_then_pushed_return
    mov word [ss:600h], sp
    mov word [ss:602h], ss
    hlt

overflow_first:
    add al, 1
    into
    ret

clear_first:
    add al, 1
    into
    add [44h], al
    ret

; AL runs through 40h, 80h (overflow), C0h and 00h
into_loop:
    mov al, 0
    mov cx, 4
.next:
    add al, 40h
    into
    inc byte [45h]
    loop .next
    ret

only_clear:
    mov al, [56h]
    add al, 1
    into
    inc byte [46h]
    ret

only_overflow:
    mov al, 7Fh
    sub al, [57h]
    add al, 1
    into
    inc byte [47h]
    ret

skipping:
    add al, 1
    into
    inc byte [48h]
.skipped:
    inc byte [49h]
    ret

; the divisor is always 0
dividing:
    mov ax, 10
    div byte [58h]
.divided:
    ret

count_handler:
    inc word [40h]
    iret

skip_handler:
    push bp
    mov bp, sp
    mov word [bp+2], skipping.skipped
    pop bp
    iret

div_handler:
    push bp
    mov bp, sp
    mov word [bp+2], dividing.divided
    pop bp
    mov al, 7Fh
    sub al, [4Ah]
    add al, 1
    into
    inc byte [4Ah]
    iret

into_then_pushed_return:
    add al, 1
    into
    mov bx, pushed_target
    push bx
    ret

pushed_target:
    inc byte [4Bh]
    ret

other_handler:
    inc word [40h]
    iret

    rb 65520-$
    jmp start
    rb 65535-$
    db 0FFh
