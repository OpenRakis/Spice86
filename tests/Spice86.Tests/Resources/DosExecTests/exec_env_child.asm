; Child of the EXEC environment isolation regression test.
;
; Finds the "EXECENV=CHILD_OWNED" entry in its own environment (PSP:002C),
; verifies the value, mutates it in place to "CHILD_MUTED", prints 'J' through
; BIOS teletype and exits with code 0x42. The mutation must land in the
; child-owned copy only: the parent verifies its supplied block is untouched.
; Exits with 0xF3 when the supplied entry is missing or holds another value.
;
; NASM syntax, assembled with: nasm -f bin exec_env_child.asm -o exec_env_child.com

        BITS 16
        ORG 0x100

PSP_ENV_PTR        EQU 0x2C
TTY_FUNC           EQU 0x0E
TTY_ATTR           EQU 0x07
TTY_PAGE           EQU 0x00

        push    cs
        pop     ds
        mov     bx, [PSP_ENV_PTR]
        mov     es, bx
        xor     di, di

entry_scan:
        mov     al, [es:di]
        cmp     al, 0
        je      exit_unexpected     ; double null reached: the supplied entry is missing
        push    di
        mov     si, entryName
name_scan:
        mov     al, [es:di]
        cmp     al, [si]
        jne     entry_scan_next
        inc     di
        inc     si
        cmp     si, entryNameEnd
        jb      name_scan
        ; "EXECENV=" matched: the value starts at ES:DI.
        mov     [valueStart], di
        mov     si, expectedValue
value_scan:
        mov     al, [es:di]
        cmp     al, [si]
        jne     exit_unexpected     ; the value is not the supplied one
        inc     di
        inc     si
        cmp     si, expectedValueEnd
        jb      value_scan
        ; The value matches: mutate it in place, same length.
        mov     bx, [valueStart]
        mov     si, mutatedValue
overwrite_value:
        mov     al, [si]
        mov     [es:bx], al
        inc     bx
        inc     si
        cmp     si, mutatedValueEnd
        jb      overwrite_value
        mov     al, 'J'
        mov     ah, TTY_FUNC
        mov     bh, TTY_PAGE
        mov     bl, TTY_ATTR
        int     0x10
        mov     ax, 0x4C42          ; exit with AL=0x42
        int     0x21

entry_scan_next:
        pop     di
        inc     di
        jmp     entry_scan

exit_unexpected:
        mov     ax, 0x4CF3          ; exit with AL=0xF3
        int     0x21

entryName           db "EXECENV="
entryNameEnd:
expectedValue       db "CHILD_OWNED"
expectedValueEnd:
mutatedValue        db "CHILD_MUTED"
mutatedValueEnd:
valueStart          dw 0