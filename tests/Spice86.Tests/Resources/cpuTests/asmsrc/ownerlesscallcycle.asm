; ownerlesscallcycle: an ownership-preserving call/loop cycle that is entered
; only by a return used as a jump.
;
; The loop body forms a two-block ownership-preserving cycle:
;   loop_call (A): call helper        ; aligned call, continuation is loop_cont
;   loop_cont (B): ...; jb loop_call  ; loops back to A
; helper's RET lands on loop_cont, so A -> B is an aligned call-continuation
; edge and B is a call-continuation target. A is reached only by B's loop-back
; jump, so nothing calls A and A is not a call target.
;
; The loop is bootstrapped by pushing loop_cont and executing RET, i.e. a return
; whose target is loop_cont. No call is open there, so the emulator records it as
; a jump and loop_cont becomes a partition root, although it is also an aligned
; call-continuation target. Without that record (an older reload dump), no root
; reaches the cycle and the ownerless-region rescue has to give it one.
;
; compile it with fasm
use16

start:
    mov ax, 0
    mov ss, ax
    mov sp, 0100h
    mov byte [cs:counter], 0

    ; Bootstrap the loop by "returning" into its continuation block, which is also
    ; the aligned call-continuation of loop_call below.
    mov ax, loop_cont
    push ax
    ret

loop_call:
    call helper
loop_cont:
    inc byte [cs:counter]
    mov al, [cs:counter]
    cmp al, 3
    jb loop_call
    mov word [ss:600h], sp
    mov word [ss:602h], ss
    mov word [ss:604h], ax
    mov word [ss:612h], counter
    hlt

helper:
    ret

counter db 0

; BIOS entry point at offset FFF0
rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
