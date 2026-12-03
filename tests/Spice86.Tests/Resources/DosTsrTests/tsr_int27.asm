; INT 27h keeps DX bytes resident and returns zero to the parent.
; build: nasm -f bin tsr_int27.asm -o tsr_int27.com
BITS 16
ORG 100h

start:
	mov dx, 0201h
	mov al, [82h]
	cmp al, '0'
	jne check_aligned
	xor dx, dx
	jmp terminate
check_aligned:
	cmp al, '1'
	jne check_maximum
	mov dx, 0200h
	jmp terminate
check_maximum:
	cmp al, '3'
	jne terminate
	mov dx, 0FFFFh
terminate:
	mov ax, 1234h
	int 27h
	mov ax, 4C7Fh
	int 21h
