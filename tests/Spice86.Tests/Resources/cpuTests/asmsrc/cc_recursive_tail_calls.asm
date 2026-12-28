; compile it with fasm
; Probe: recursive functions that end in a jump to another function. A typed call removes the
; "mov cx, n" before the call, so the next call seems to read the CX the call before it left. CX then
; counts as an output, the jump target does not return it, and the signature is refused again.
; DS = SS = 2000h, SP = 1000h. [310h] = 0005h is read through DI.
; Each section jumps to a function of its own. start calls that one too, which makes it a method.
; S1 a function that calls itself twice, called three times; results [40h] [42h] [44h].
; S2 a function that jumps to one that stays untyped because of its int; results [46h] [48h].
; S3 a function that calls itself once, called twice; results [4Ah] [4Ch].
; S4 two functions that call each other, each called by start; results [4Eh] [50h].
; S5 a function with inputs of its own that calls the one of S3; results [52h] [54h]. It keeps its
; signature when the function it calls loses its own.
use16
start:
    mov ax, 2000h
    mov ds, ax
    mov ss, ax
    mov sp, 1000h
    xor ax, ax
    mov es, ax
    mov word [es:60h*4], add_bx
    mov [es:60h*4+2], cs
    cld
    mov word [310h], 0005h
    mov di, 310h
    mov bx, 0100h

    xor ax, ax
    mov cx, 2
    call s1_self
    mov [40h], ax
    xor ax, ax
    mov cx, 3
    call s1_self
    mov [42h], ax
    mov cx, 4
    call s1_self
    mov [44h], ax

    xor ax, ax
    mov cx, 3
    call s2_self
    mov [46h], ax
    xor ax, ax
    mov cx, 4
    call s2_self
    mov [48h], ax

    xor ax, ax
    mov cx, 3
    call s3_self
    mov [4Ah], ax
    xor ax, ax
    mov cx, 4
    call s3_self
    mov [4Ch], ax

    xor ax, ax
    mov cx, 3
    call s4_first
    mov [4Eh], ax
    xor ax, ax
    mov cx, 4
    call s4_second
    mov [50h], ax

    mov cx, 4
    mov bx, 54h
    xor ax, ax
    call s5_caller
    mov [52h], ax

    xor ax, ax
    call s2_next
    call s1_next
    call s3_next
    call s4_next
    mov word [ss:600h], sp
    mov word [ss:602h], ss
    hlt

s1_self:
    call add_from_di
    dec cx
    jle s1_done
    call s1_self
    call s1_self
    jmp s1_next
s1_done:
    ret

s2_self:
    call add_from_di
    dec cx
    jz s2_done
    call s2_self
    jmp s2_next
s2_done:
    ret

s3_self:
    call add_from_di
    dec cx
    jz s3_done
    call s3_self
    jmp s3_next
s3_done:
    ret

s4_first:
    call add_from_di
    dec cx
    jz s4_first_done
    call s4_second
    jmp s4_next
s4_first_done:
    ret

s4_second:
    call add_from_di
    dec cx
    jz s4_second_done
    call s4_first
    jmp s4_next
s4_second_done:
    ret

s5_caller:
    mov word [bx], 1
    call s3_self
    ret

add_from_di:
    add ax, [di]
    ret

s1_next:
    inc ax
    ret

s2_next:
    int 60h
    inc ax
    ret

s3_next:
    inc ax
    ret

s4_next:
    inc ax
    ret

add_bx:
    add ax, bx
    iret

rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
