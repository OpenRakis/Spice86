; compile it with fasm
; Record-array transition-bound fixture: an inline search loop leaves DI on a
; 14-byte record and a chain of single-instruction `jmp short` blocks sits
; between the hit and `call word [cs:di+0Ch]`, so the backward walk from the
; site crosses one block change per hop plus the loop-body blocks.
;
;   P (observed site): a chain whose path to the `add di,14` step crosses 10
;       block changes, inside the walk's transition bound of 16 but outside
;       the old bound of 4. Discovery (key record 0) observes h_p0; the
;       unobserved run finds record 2 and must reach h_p2 through the guarded
;       case.
;   N (negative twin, observed site, golden-only): the same shape with a
;       chain crossing 17 block changes, one past the bound, and the key
;       fixed to KEY0 in both runs. The site keeps only its observed target
;       h_n0 and the golden gains no record handler cases.
;
; Selector byte at DS:0500h: 0 = discovery run, 1 = unobserved run. DS = 0,
; CS = image (F000); record reads use cs: overrides.
;
; Result bytes at DS:0400h..0406h:
;   [0400] = 02 when the program completed
;   [0401..0403] = h_p0..h_p2   (P, list_p)
;   [0404..0406] = h_n0..h_n2   (N, list_n)

use16

KEY0 = 0x11
KEY1 = 0x22
KEY2 = 0x33

start:
    ; zero the marker bytes 0400..041F (ES = DS = 0)
    push ds
    pop es
    mov di, 0x0400
    mov cx, 0x20
    xor ax, ax
    cld
    rep stosb

    ; Warmup: observed calls give the handlers their return evidence.
    call h_p0
    call h_p1
    call h_p2
    call h_n0
    call h_n1
    call h_n2

; --- P: jump chain of 8 hops between the hit and the site (10 transitions) ---
    call key_for_selector               ; AL = KEY0 (discovery) or KEY2 (unobserved)
    mov di, list_p
    mov cx, 3
.l:
    cmp byte [cs:di], al
    je p_hit
    add di, 14
    loop .l
    jmp p_done
p_hit:
    jmp short p_h1
p_h1:
    jmp short p_h2
p_h2:
    jmp short p_h3
p_h3:
    jmp short p_h4
p_h4:
    jmp short p_h5
p_h5:
    jmp short p_h6
p_h6:
    jmp short p_h7
p_h7:
    jmp short p_site
p_site:
    call word [cs:di+0x0C]
p_done:

; --- N: jump chain of 15 hops (17 transitions, one past the bound), key fixed ---
    mov al, KEY0
    mov di, list_n
    mov cx, 3
.l:
    cmp byte [cs:di], al
    je n_hit
    add di, 14
    loop .l
    jmp n_done
n_hit:
    jmp short n_h1
n_h1:
    jmp short n_h2
n_h2:
    jmp short n_h3
n_h3:
    jmp short n_h4
n_h4:
    jmp short n_h5
n_h5:
    jmp short n_h6
n_h6:
    jmp short n_h7
n_h7:
    jmp short n_h8
n_h8:
    jmp short n_h9
n_h9:
    jmp short n_h10
n_h10:
    jmp short n_h11
n_h11:
    jmp short n_h12
n_h12:
    jmp short n_h13
n_h13:
    jmp short n_h14
n_h14:
    jmp short n_site
n_site:
    call word [cs:di+0x0C]
n_done:

    mov byte [0x0400], 2
    hlt

; AL = search key: KEY0 when the selector is 0, KEY2 otherwise.
key_for_selector:
    mov bl, byte [0x0500]
    xor bh, bh
    mov al, byte [cs:key_sel+bx]
    ret
key_sel:
    db KEY0, KEY2

; ---------------------------------------------------------------------------
; Records: key byte, 11 bytes of payload, handler word at +0Ch.
; ---------------------------------------------------------------------------

macro NEARREC key, handler {
    db key
    rb 11
    dw handler
}

list_p:
    NEARREC KEY0, h_p0
    NEARREC KEY1, h_p1
    NEARREC KEY2, h_p2

list_n:
    NEARREC KEY0, h_n0
    NEARREC KEY1, h_n1
    NEARREC KEY2, h_n2

h_p0:  inc byte [0x0401]
       ret
h_p1:  inc byte [0x0402]
       ret
h_p2:  inc byte [0x0403]
       ret
h_n0:  inc byte [0x0404]
       ret
h_n1:  inc byte [0x0405]
       ret
h_n2:  inc byte [0x0406]
       ret

rb 65520-$
jmp start
rb 65535-$
db 0ffh
