; EXEC environment isolation regression test.
;
; The parent allocates its own environment block holding one distinctive entry,
; supplies it to EXEC through the parameter block (EPB.EnvironmentSegment) and
; runs the child. The child must receive the supplied entry in a child-owned
; block, mutate the value in place and exit with code 0x42. The parent verifies
; the exit code and that its supplied block still holds the original value
; after the child terminated.
;
; Milestone characters through BIOS teletype (INT 10h AH=0Eh):
;   E - supplied environment block built with the entry to supply
;   J - child found the supplied entry (printed by the child)
;   C - child exited with the expected code 0x42
;   I - supplied block still holds the original value after the child exited
; Expected final string in video memory: "EJCI"
;
; NASM syntax, assembled with: nasm -f bin exec_env_parent.asm -o exec_env_parent.com

        BITS 16
        ORG 0x100

PSP_ENV_PTR        EQU 0x2C
TTY_FUNC           EQU 0x0E
TTY_ATTR           EQU 0x07
TTY_PAGE           EQU 0x00

%macro PRINT 1
        mov     al, %1
        call    WriteTty
%endmacro

start:
        push    cs
        pop     ds
        push    ds
        pop     es

        ; Shrink the allocation so the child process fits: a COM file grabs all
        ; available memory by default.
        mov     dx, end_of_program
        sub     dx, 0x100           ; subtract ORG offset to get size from start
        add     dx, 0x030F          ; add PSP (0x100) + stack (0x200) + rounding (15)
        shr     dx, 4               ; convert bytes to paragraphs
        mov     bx, dx
        mov     ah, 0x4A
        int     0x21
        jc      shrink_fail

        ; Allocate the environment block to supply and write the entry:
        ; "EXECENV=CHILD_OWNED" + NUL + NUL (double-null terminator).
        mov     ah, 0x48
        mov     bx, 4
        int     0x21
        jc      alloc_fail
        mov     [suppliedEnvSeg], ax
        mov     es, ax
        mov     si, suppliedEntry
        xor     di, di
copy_entry:
        mov     al, [si]
        mov     [es:di], al
        inc     si
        inc     di
        cmp     al, 0
        jne     copy_entry
        mov     byte [es:di], 0     ; second NUL: double-null terminator
        push    cs
        pop     es

        PRINT   'E'

        ; EXEC the child with the supplied environment segment.
        call    InitExecParamBlock
        mov     ax, [suppliedEnvSeg]
        mov     [execParam + 0x00], ax
        lea     dx, [childName]
        mov     ax, 0x4B00
        push    cs
        pop     es
        mov     bx, execParam
        int     0x21
        jc      exec_fail

        ; The child must have found the supplied entry and exited with 0x42.
        mov     ah, 0x4D
        int     0x21
        cmp     al, 0x42
        jne     exitcode_fail
        PRINT   'C'

        ; The supplied block must be untouched: the child's mutation went to its
        ; own copy, not to the caller's block.
        mov     es, [suppliedEnvSeg]
        xor     bx, bx
verify_scan:
        mov     si, suppliedEntry
        add     si, bx
        mov     al, [es:bx]
        cmp     al, [si]
        jne     verify_fail
        cmp     al, 0
        je      verify_ok
        inc     bx
        jmp     verify_scan
verify_ok:
        PRINT   'I'
        jmp     done
verify_fail:
        push    cs
        pop     es
        PRINT   'i'
        jmp     done

shrink_fail:
        PRINT   's'
        hlt
alloc_fail:
        PRINT   'a'
        hlt
exec_fail:
        PRINT   'x'
        hlt
exitcode_fail:
        PRINT   'c'
        hlt

done:
        hlt

; ---------------------------------------------------------------------------
; Helpers
; ---------------------------------------------------------------------------
InitExecParamBlock:
        mov     word [execParam + 0x00], 0          ; environment segment, set by the caller
        mov     word [execParam + 0x02], cmdTail
        mov     word [execParam + 0x04], cs
        mov     word [execParam + 0x06], 0xFFFF     ; FCB1 offset ignored
        mov     word [execParam + 0x08], 0xFFFF     ; FCB1 segment ignored
        mov     word [execParam + 0x0A], 0xFFFF     ; FCB2 offset ignored
        mov     word [execParam + 0x0C], 0xFFFF     ; FCB2 segment ignored
        mov     word [execParam + 0x0E], 0
        mov     word [execParam + 0x10], 0
        mov     word [execParam + 0x12], 0
        mov     word [execParam + 0x14], 0
        ret

WriteTty:
        mov     ah, TTY_FUNC
        mov     bh, TTY_PAGE
        mov     bl, TTY_ATTR
        int     0x10
        ret

; ---------------------------------------------------------------------------
; Data
; ---------------------------------------------------------------------------
suppliedEnvSeg     dw 0
suppliedEntry       db "EXECENV=CHILD_OWNED", 0

execParam           times 0x16 db 0

cmdTail:
        db 0                       ; length = 0
        db 0x0D                    ; terminating carriage return

childName           db "EXEC_ENV_CHILD.COM", 0

end_of_program: