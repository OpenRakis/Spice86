; Build: fasm caller_managed_child_does_not_consume_exec_snapshot_child.asm caller_managed_child_does_not_consume_exec_snapshot_child.com
; The EXEC child of the caller-managed-child EXEC snapshot fixture: selects the parent PSP with
; AH=50h, creates a caller-managed child under it with AH=55h, points that child's terminate
; address at this program's resume label, then terminates the caller-managed child. The resume
; must see the fallback registers (DS=ES=parent PSP) because the pending EXEC snapshot belongs
; to this program's own EXEC launch: it must reach the parent when this program terminates,
; not when the caller-managed child terminates. This program then restores its own PSP as
; current and terminates it, which is the resume the snapshot must serve.
use16
org 100h

result_port equ 0999h
failure equ 0FFh
caller_managed_psp equ 2000h

start:
    ; Remember this program's own PSP: the caller-managed child must be created under the
    ; parent PSP, so the parent PSP must become current first.
    mov ah, 62h
    int 21h
    mov di, bx
    mov es, bx
    mov ax, [es:0016h]
    mov bx, ax
    mov ah, 50h
    int 21h

    ; Create the caller-managed child under the parent PSP.
    mov dx, caller_managed_psp
    mov si, 0010h
    mov ah, 55h
    int 21h

    ; Point the caller-managed child's terminate address at this program's resume label.
    mov ax, caller_managed_psp
    mov es, ax
    mov word [es:000Ah], resumed
    mov [es:000Ch], cs

    mov ax, 4C00h
    int 21h
    ; control resumes here when the caller-managed child terminates. Only register work
    ; from here on: DS is chosen by the emulator, so no DS-relative data access.
resumed:
    mov ah, 62h
    int 21h
    ; The caller-managed child's terminate must leave the fallback registers
    ; DS=ES=parent PSP, not the pending EXEC snapshot.
    mov ax, ds
    cmp ax, bx
    jne failed
    mov ax, es
    cmp ax, bx
    jne failed

    ; Restore this program's own PSP as current and terminate it: the snapshot of
    ; this program's EXEC launch must reach the parent at that terminate.
    mov bx, di
    mov ah, 50h
    int 21h
    mov ax, 4C00h
    int 21h

failed:
    mov al, failure
    mov dx, result_port
    out dx, al
    hlt