; compile it with fasm
; Probe: call chains deeper than any fixed number of analysis rounds, and calls that form a cycle.
; DS = SS = 2000h, SP = 1000h. [300h] = 0100h is read through SI, [310h] = 0001h through DI.
; S1 twelve nested calls: only the last one reads [SI], so every level gets its return proof and
; its parameter name from the level below; result [40h].
; S2 a typed method that calls itself: SI is an index it reads, DI is an index of the leaf it calls
; and a parameter it passes to itself; result [42h].
; Results: [40h]=010Bh [42h]=0305h [44h]=0008h.
use16
start:
    mov ax, 2000h
    mov ds, ax
    mov ss, ax
    mov sp, 1000h
    cld
    mov word [300h], 0100h
    mov word [310h], 0001h
    mov si, 300h
    mov di, 310h
    xor ax, ax
    call level0
    mov [40h], ax
    xor ax, ax
    mov cx, 3
    call s2_self
    mov [42h], ax
    mov ax, 7
    call add_one
    mov [44h], ax
    mov word [ss:600h], sp
    mov word [ss:602h], ss
    hlt

rept 11 n:0, below:1 {
level#n:
    inc ax
    call level#below
    ret
}
level11:
    add ax, [si]
    ret

s2_self:
    add ax, [si]
    call add_from_di
    dec cx
    jz s2_done
    call s2_self
    jmp add_one
s2_done:
    ret

add_from_di:
    add ax, [di]
    ret

add_one:
    inc ax
    ret

rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
