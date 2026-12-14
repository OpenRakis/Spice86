; Build: fasm caller_managed_child_does_not_consume_exec_snapshot.asm caller_managed_child_does_not_consume_exec_snapshot.com
; The parent of the caller-managed-child EXEC snapshot fixture: EXECs CHILD.COM while DS points
; at the filename scratch segment, then verifies that the DS/ES snapshot of that EXEC launch
; reaches the parent when the EXEC child itself terminates, and not when a caller-managed child
; created under the parent PSP with AH=55h terminates first.
use16
org 100h

result_port equ 0999h
success equ 00h
failure equ 0FFh
filename_segment equ 3000h
parent_block_paragraphs equ 100h
parent_stack_top equ 0FF0h

start:
    ; The initial COM load gives the parent the largest free conventional block. Shrink it before
    ; the EXEC so the child's environment has free memory to be allocated from, and keep the
    ; stack inside the retained memory.
    mov bx, parent_block_paragraphs
    mov ah, 4Ah
    int 21h
    jc failed
    mov sp, parent_stack_top

    ; The test is only meaningful when the parent PSP segment differs from the filename
    ; scratch segment: the snapshot this EXEC stores is (filename_segment, parent PSP).
    mov ah, 62h
    int 21h
    cmp bx, filename_segment
    je failed

    ; The EXEC parameter block is read from ES:BX and lives in this program's own segment.
    mov [param_command_tail+2], cs
    mov [param_fcb1+2], cs
    mov [param_fcb2+2], cs

    ; Write the ASCIIZ filename at 3000h:0000 through ES:DI.
    mov ax, filename_segment
    mov es, ax
    mov si, child_name
    xor di, di
    mov cx, child_name_end - child_name
    rep movsb

    ; The 4B00h handler reads the ASCIIZ filename from DS:DX and the parameter block from
    ; ES:BX: make DS name the filename scratch segment and ES name this program's segment.
    mov ax, filename_segment
    mov ds, ax
    push cs
    pop es

    xor dx, dx
    mov bx, param_block
    mov ax, 4B00h
    int 21h
    ; EXEC must have run the child: a carry means the launch failed and the checks below
    ; would compare the parent's own registers instead of the child's snapshot.
    jc failed
    ; control resumes here when the EXEC child terminates.
    mov ah, 62h
    int 21h
    ; The snapshot of this EXEC launch must reach the parent now: DS is the filename
    ; scratch segment the parent held at the EXEC call and ES is the parent PSP in BX.
    mov ax, ds
    cmp ax, filename_segment
    jne failed
    mov ax, es
    cmp ax, bx
    jne failed

    mov al, success
    jmp write_result

failed:
    mov al, failure

write_result:
    mov dx, result_port
    out dx, al
    hlt

child_name db 'CHILD.COM', 0
child_name_end:
command_tail db 0, 0Dh
empty_fcb db 0, 11 dup (' '), 0, 0, 0, 0
param_block:
    dw 0
param_command_tail dw command_tail, 0
param_fcb1 dw empty_fcb, 0
param_fcb2 dw empty_fcb, 0