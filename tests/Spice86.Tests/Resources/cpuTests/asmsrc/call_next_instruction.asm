; Build: fasm call_next_instruction.asm ../call_next_instruction.bin
use16

; A call to the instruction right after it, which pops the return address: code reads its own address
; this way. The called code starts at the address the call would return to, but the call never returns.
;
; The result lives in low RAM (segment 0). DS = 0 throughout.

start:
    mov ax, 0
    mov ds, ax
    mov ss, ax
    mov sp, 0x100
    mov word [0x00], 0              ; the address of next

    call read_address
    hlt

read_address:
    call next
next:
    pop ax
    mov [0x00], ax
    ret                             ; returns for read_address

; BIOS entry point at offset FFF0
rb 65520-$
    jmp start
rb 65535-$
    db 0FFh
