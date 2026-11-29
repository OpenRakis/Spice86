; compile with fasm
; outer_tail tail-jumps to leaf_return. leaf_return returns the AX and BX values
; written through dropped_tail, which tail-jumps to a method containing an int.
; The direct calls in start make the tail targets separate partitions; the second
; dropped_tail calls from leaf_return take the tail path while the direct one takes
; its ret path, so the callee is proved to return before tail resolution drops it.
; Dropping dropped_tail from the typed set makes leaf_return's outputs machine
; state in the second refinement, while tail-only outer_tail has no return exit
; whose outputs can drop. Their confirmed tail-call signatures diverge.
; DS = SS = 2000h. Results (words): 40h = AX, 42h = BX, 44h = FLAGS.
use16

start:
    mov ax, 2000h
    mov ds, ax
    mov ss, ax
    mov sp, 1000h
    xor ax, ax
    mov es, ax
    mov word [es:60h*4], handler
    mov [es:60h*4+2], cs
    mov ax, 2000h
    mov es, ax
    call untyped_int
    mov cx, 1
    call dropped_tail
    call leaf_return
    call outer_tail
    pushf
    pop dx
    mov [40h], ax
    mov [42h], bx
    mov [44h], dx
    mov word [ss:600h], sp
    mov word [ss:602h], ss
    hlt

outer_tail:
    jmp leaf_return

dropped_tail:
    test cx, cx
    jz dropped_tail_int
    mov bx, 1234h
    ret
dropped_tail_int:
    mov bx, 1234h
    jmp untyped_int

leaf_return:
    mov cx, 0
    call dropped_tail
    ret

untyped_int:
    int 60h
    ret

handler:
    mov ax, bx
    iret

    rb 65520-$
    jmp start
    rb 65535-$
    db 0FFh
