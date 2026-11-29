; compile with fasm
; The interrupt shadow of sti, mov ss and pop ss: interrupts are recognized only after the
; next instruction. The machine posts an IRQ 12 before the run, so it is pending at
; the sti. The program's int 74h handler records SS, SP and the pushed IP at its
; entry; the program stores the values the interpreter gives next to them. The
; variant flag at 0000h:0500h selects the path:
;   flag clear - sti, then mov ss starts the fallthrough block, then mov sp: the
;     delivery comes after mov sp, on the new stack.
;   flag 1     - the same, but mov sp heads a loop: the back edge targets it.
;   flag 2     - sti right before a loop header: the delivery comes after the
;     header's first instruction.
;   flag 3     - the flag clear path with pop ss in place of mov ss.
;   flag 4     - a loop whose body is one block with a mov ss. IRQ 12 is masked until
;     pass 6 unmasks it: the delivery comes before pass 7, as the shadow is over.
;   flag 5     - two loops that modify the instruction after mov ss, then after sti.
;   flag 6     - a loop in which a breakpoint can jump to another mov sp after mov ss.
; IRQ 12 stays masked on the paths of flags 5 and 6. Their loops are at fixed addresses.
; Result region (3000h:0000h): 0000h = delivery count, 0002h/0004h/0006h =
; recorded SS/SP/IP, 0008h/000Ah/000Ch = expected SS/SP/IP, 000Eh = finished
; loop passes (flags 4 to 6), 0010h = the passes the handler saw.
use16
deliveries = 0x0000
rec_ss = 0x0002
rec_sp = 0x0004
rec_ip = 0x0006
exp_ss = 0x0008
exp_sp = 0x000A
exp_ip = 0x000C
passes = 0x000E
rec_passes = 0x0010

start:
    mov ax, 2000h
    mov ds, ax
    mov ss, ax
    mov sp, 1000h
    xor ax, ax
    mov es, ax
    mov word [es:01D0h], frame_recorder
    mov ax, cs
    mov word [es:01D2h], ax
    mov al, [es:0500h]
    mov dx, 3000h
    mov es, dx
    mov bx, 2800h       ; new stack segment
    mov cx, 0800h       ; new stack pointer
    cmp al, 1
    je ss_loop_path
    cmp al, 2
    je sti_loop_path
    cmp al, 3
    je pop_ss_path
    cmp al, 4
    je ss_block_path
    cmp al, 5
    je modified_path
    cmp al, 6
    je redirect_path
    mov word [es:exp_ss], bx
    mov word [es:exp_sp], 0800h - 6
    mov word [es:exp_ip], ss_done
    sti                 ; ends its block: mov ss starts the fallthrough block
    mov ss, bx          ; its shadow covers mov sp
    mov sp, cx
ss_done:
    cli
    hlt

ss_loop_path:
    mov word [es:exp_ss], bx
    mov word [es:exp_sp], 0800h - 6
    mov word [es:exp_ip], ss_loop_body
    mov dx, 2
    sti
    mov ss, bx          ; ends its block: the back edge below targets mov sp
ss_loop_head:
    mov sp, cx
ss_loop_body:
    dec dx
    jnz ss_loop_head
    cli
    hlt

sti_loop_path:
    mov word [es:exp_ss], 2000h
    mov word [es:exp_sp], 1000h - 6
    mov word [es:exp_ip], sti_loop_next
    mov dx, 2
    sti                 ; ends its block: the loop header follows
sti_loop_head:
    dec dx
sti_loop_next:
    jnz sti_loop_head
    cli
    hlt

pop_ss_path:
    mov word [es:exp_ss], bx
    mov word [es:exp_sp], 0800h - 6
    mov word [es:exp_ip], pop_ss_done
    push bx
    sti                 ; ends its block: pop ss starts the fallthrough block
    pop ss              ; its shadow covers mov sp
    mov sp, cx
pop_ss_done:
    cli
    hlt

ss_block_path:
    mov word [es:exp_ss], bx
    mov word [es:exp_sp], 0800h - 6
    mov word [es:exp_ip], ss_block_loop
    mov al, 0FFh        ; mask IRQ 12 on the slave PIC
    out 0A1h, al
    mov si, slave_masks
    mov dx, 10
    sti
    nop
ss_block_loop:
    mov ss, bx
    mov sp, cx
    mov al, [cs:si]
    out 0A1h, al
    inc si
    inc word [es:passes]
    dec dx
    jnz ss_block_loop
    cli
    hlt

slave_masks:            ; pass 6 unmasks IRQ 12 (bit 4)
    db 5 dup (0FFh)
    db 5 dup (0EFh)

modified_path:
    mov al, 0FFh        ; mask IRQ 12 on the slave PIC
    out 0A1h, al
    mov dx, bx          ; the loops use DX as SS, and BX or DI as SP
    mov bx, cx
    mov di, cx
    mov cx, 10
    sti
    jmp selectorloop

redirect_path:
    mov al, 0FFh        ; mask IRQ 12 on the slave PIC
    out 0A1h, al
    mov dx, bx
    mov bx, cx
    mov di, cx
    mov cx, 10
    sti
    jmp redirectloop

frame_recorder:
    push bp
    mov bp, sp          ; [bp+2] = pushed IP, [bp+4] = CS, [bp+6] = FLAGS
    push ax
    push ds
    mov ax, 3000h
    mov ds, ax
    inc word [deliveries]
    mov ax, [passes]
    mov [rec_passes], ax
    mov ax, ss
    mov [rec_ss], ax
    lea ax, [bp+2]      ; SP at handler entry
    mov [rec_sp], ax
    mov ax, [bp+2]
    mov [rec_ip], ax
    mov al, 20h         ; non-specific EOI, slave then master
    out 0A0h, al
    out 20h, al
    pop ds
    pop ax
    pop bp
    iret

; Each pass changes the instruction after mov ss: mov sp, bx or mov sp, di.
rb 200h-$
selectorloop:
    xor byte [cs:spload+1], 20h
    jmp selectorbody
rb 210h-$
selectorbody:
    mov ss, dx
spload:                 ; F000:0212
    db 89h, 0DCh
    inc word [es:passes]
    dec cx
    jnz selectorloop
    mov cx, 10
    jmp stiloop

; Each pass changes the instruction after sti: mov si, bx or mov si, di.
rb 230h-$
stiloop:
    cli
    xor byte [cs:siload+1], 20h
    jmp stibody
rb 240h-$
stibody:
    sti
siload:                 ; F000:0241
    db 89h, 0DEh
    inc word [es:passes]
    dec cx
    jnz stiloop
    cli
    hlt

; A breakpoint can send the mov sp of this loop to otherspload.
rb 260h-$
redirectloop:
    mov ss, dx
redirectedspload:       ; F000:0262
    mov sp, bx
redirectend:
    inc word [es:passes]
    dec cx
    jnz redirectloop
    cli
    hlt
rb 280h-$
otherspload:            ; F000:0280
    mov sp, di
    jmp redirectend

    rb 65520-$
    jmp start
    rb 65535-$
    db 0FFh
