; Build: fasm unreliable_register_paths.asm ../unreliable_register_paths.bin
use16

; Methods that end with a register changed by other code than their own: a callee or a BIOS service that
; returns its value in AX, a method entered by a push and ret, a callee that returns past its caller, and
; the code a fault resumes at. No caller reads the registers, so the generated code does not keep them.
;
; DS = SS = 2000h. Results go to offsets 04h-13h.

start:
    mov ax, 0
    mov es, ax
    mov word [es:0x00], fault_handler ; IVT entry of the divide error
    mov word [es:0x02], cs
    mov ax, 0x2000
    mov ds, ax
    mov ss, ax
    mov sp, 0x1000

    call faults                     ; first, because a fault reads every register set before it
    mov cx, 5
    call store_result
    call store_memory_size
    call jump_to_tail
    call tail
    call calls_abandoned
    call loops_through_tail
    call other_loop
    hlt

store_result:                       ; changes AX and CX through compute only
    call compute
    mov [0x04], ax
    ret

store_memory_size:                  ; changes AX through the BIOS service only
    int 0x12
    mov [0x12], ax
    ret

compute:
    mov ax, 0
add_next:
    add ax, cx
    dec cx
    jnz add_next
    ret

jump_to_tail:                       ; changes DX through tail only
    push tail
    ret

tail:
    inc word [0x06]
    mov dx, 0x1234
    ret

calls_abandoned:                    ; changes BX through abandoned only
    call abandoned
    inc word [0x08]
    ret

abandoned:
    call returns_past_caller
    db 0F4h                         ; never reached

returns_past_caller:
    add sp, 2                       ; drops the return address in abandoned
    mov bx, 0x2222
    inc word [0x0A]
    ret

faults:                             ; changes SI in the handler and DI after it
    mov cx, 0
    mov ax, 7
    div cx
    inc word [0x0C]
    mov di, 0x3333
    ret

fault_handler:
    mov si, 0x4444
    push bp
    mov bp, sp
    add word [bp + 2], 2            ; resumes after the div
    pop bp
    iret

loops_through_tail:                 ; changes BP in shared, which jumps back
    mov cx, 2
loop_top:
    inc word [0x0E]
    dec cx
    jnz shared
    ret

other_loop:
    mov cx, 1
shared:
    mov bp, 0x5555
    inc word [0x10]
    jmp loop_top

; BIOS entry point at offset FFF0
rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
