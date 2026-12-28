; Build: fasm call_returns_into_other_function.asm ../call_returns_into_other_function.bin
use16

; A call whose callee skips an operand byte by moving the stacked return address, where the address
; it returns to starts another function: shared is also called on its own. The call is therefore the
; only instruction of wrapper, and the code after the operand byte belongs to shared.
;
; Counters live in low RAM (segment 0). DS = 0 throughout.

start:
    mov ax, 0
    mov ds, ax
    mov ss, ax
    mov sp, 0x100
    mov word [0x00], 0              ; runs of shared
    mov word [0x02], 0              ; runs of skip_operand

    call wrapper
    call shared
    hlt

wrapper:
    call skip_operand
    db 0F4h                         ; operand byte (hlt): wrongly executing it stops the run
shared:
    inc word [0x00]
    ret

skip_operand:
    inc word [0x02]
    mov bp, sp
    inc word [bp]                   ; rewrite the stacked return IP: land past the operand byte
    ret

; BIOS entry point at offset FFF0
rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
