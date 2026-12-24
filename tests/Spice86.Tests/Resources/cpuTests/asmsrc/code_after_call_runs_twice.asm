; compile with fasm
; A call whose target is the instruction after it runs the code there twice:
; once as the callee and once after its return. The call reaches that
; instruction by the call and by the return.
; DS = SS = 2000h. Results: 40h, 41h, 42h = 2, runs of each routine body.
use16

start:
    cli
    mov ax, 2000h
    mov ds, ax
    mov ss, ax
    mov sp, 1000h
    call near_direct
    call near_indirect
    call far_direct
    mov word [ss:600h], sp
    mov word [ss:602h], ss
    hlt

near_direct:
    call near_body
near_body:
    inc byte [40h]
    ret

near_indirect:
    mov bx, indirect_body
    call bx
indirect_body:
    inc byte [41h]
    ret

far_direct:
    push cs
    call far_entry
    ret
far_entry:
    call 0F000h:far_body
far_body:
    inc byte [42h]
    retf

    rb 65520-$
    jmp start
    rb 65535-$
    db 0FFh
