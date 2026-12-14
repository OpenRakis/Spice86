; INT 27h with SP parked at the resize boundary: the interrupt frame the
; generated path pushes lands exactly where the free MCB must be created
; when DX clamps to the six-paragraph minimum. build: nasm -f bin tsr_int27_mcb_sp.asm -o tsr_int27_mcb_sp.com
BITS 16
ORG 100h

start:
	mov sp, 0066h
	xor dx, dx
	int 27h