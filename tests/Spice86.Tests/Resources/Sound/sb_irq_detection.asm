[bits 16]
[org 0x100]

DSP_RESET equ 0x226
DSP_READ equ 0x22A
DSP_WRITE equ 0x22C
DSP_STATUS equ 0x22E
RESULT_PORT equ 0x999
DMA_BYTES equ 128

    cli
    jmp short start
cold_return_address:
    dw cold_return

start:
    push cs
    pop ds
    xor ax, ax
    mov es, ax
    mov word [es:0x0F * 4], irq7
    mov [es:0x0F * 4 + 2], cs
    mov al, 0x7F
    out 0x21, al
    sti

    mov dx, DSP_RESET
    mov al, 1
    out dx, al
    in al, dx
    in al, dx
    in al, dx
    in al, dx
    xor al, al
    out dx, al
    mov cx, 0xFFFF
.reset_wait:
    mov dx, DSP_STATUS
    in al, dx
    test al, 0x80
    jnz .reset_read
    loop .reset_wait
    jmp reset_failure
.reset_read:
    mov dx, DSP_READ
    in al, dx
    cmp al, 0xAA
    jne reset_failure

    ; Warm DSP and runtime paths without executing the cold return.
    mov bp, 2
.probe:
    mov byte [detected_irq], 0
    mov al, 5
    out 0x0A, al
    xor al, al
    out 0x0C, al
    mov al, 0x49
    out 0x0B, al
    mov ax, cs
    mov cl, 4
    shl ax, cl
    add ax, sample
    out 2, al
    mov al, ah
    out 2, al
    mov al, DMA_BYTES - 1
    out 3, al
    xor al, al
    out 3, al
    mov ax, cs
    mov cl, 12
    shr ax, cl
    out 0x83, al
    mov al, 1
    out 0x0A, al

    mov dx, DSP_WRITE
    mov al, 0x40
    call write_dsp
    mov al, 100
    call write_dsp
    mov al, 0x14
    call write_dsp
    mov al, DMA_BYTES - 1
    call write_dsp
    cmp bp, 2
    je .warmup
    call last_byte
    mov cx, 0xFFFF
    mov byte [detected_irq], 0
    jmp .wait_count
.warmup:
    xor al, al
    call write_dsp
    mov cx, 0xFFFF
.wait_count:
    mov si, 0xFFFF
.irq_wait:
    cmp byte [detected_irq], 7
    je .received
    loop .irq_wait
    dec si
    jnz .irq_wait
    jmp failure
.received:
    dec bp
    jnz .probe
    jmp success
failure:
    mov al, 0xFF
    jmp report
reset_failure:
    mov al, 0xFE
    jmp report
success:
    xor al, al
report:
    cli
    push ax
    mov dx, 0x998
    mov al, [irq_count]
    out dx, al
    mov al, [detected_irq]
    out dx, al
    pop ax
    mov dx, RESULT_PORT
    out dx, al
    hlt

write_dsp:
    mov ah, al
.wait:
    in al, dx
    test al, 0x80
    jnz .wait
    mov al, ah
    out dx, al
    ret

last_byte:
    xor al, al
    out dx, al
cold_return:
    ret

irq7:
    push ax
    push dx
    mov byte [cs:detected_irq], 7
    inc byte [cs:irq_count]
    mov dx, DSP_STATUS
    in al, dx
    mov al, 0x20
    out 0x20, al
    pop dx
    pop ax
    iret

detected_irq: db 0
irq_count: db 0
sample: times DMA_BYTES db 0x80
