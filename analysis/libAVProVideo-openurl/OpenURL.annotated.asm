; libAVProVideo.so - OpenURL path (AArch64)
; Reconstructed from ELF .dynsym + .rela.plt + Capstone. Not original source.
; Branch targets are annotated as PLT:<import> or FUNC:<local symbol>.

; ===== FT_AVPPlayerOpenURL (exported C API thunk) =====
0x00adfc: b        #0x13b50  ; -> PLT:OHOSAVPlayerWrapper::OpenURL(char const*) (_ZN19OHOSAVPlayerWrapper7OpenURLEPKc)

; ===== OHOSAVPlayerWrapper::OpenURL(char const*) =====
0x00ae00: sub      sp, sp, #0x90
0x00ae04: stp      x29, x30, [sp, #0x50]
0x00ae08: str      x23, [sp, #0x60]
0x00ae0c: stp      x22, x21, [sp, #0x70]
0x00ae10: stp      x20, x19, [sp, #0x80]
0x00ae14: add      x29, sp, #0x50
0x00ae18: adrp     x8, #0x15000
0x00ae1c: mov      x20, x0
0x00ae20: mov      x0, x1
0x00ae24: mov      x19, x1
0x00ae28: ldr      x8, [x8, #0x5f0]
0x00ae2c: ldr      x8, [x8]
0x00ae30: stur     x8, [x29, #-8]
0x00ae34: bl       #0x13b60  ; -> PLT:strlen
0x00ae38: cmn      x0, #0x10
0x00ae3c: b.hs     #0xb224
0x00ae40: mov      x21, x0
0x00ae44: cmp      x0, #0x17
0x00ae48: b.hs     #0xae68
0x00ae4c: sub      x8, x29, #0x20
0x00ae50: lsl      w9, w21, #1
0x00ae54: orr      x0, x8, #1
0x00ae58: add      x22, x0, x21
0x00ae5c: sturb    w9, [x29, #-0x20]
0x00ae60: cbnz     x21, #0xae88
0x00ae64: b        #0xae94  ; -> 0xae94
0x00ae68: add      x8, x21, #0x10
0x00ae6c: and      x22, x8, #0xfffffffffffffff0
0x00ae70: mov      x0, x22
0x00ae74: bl       #0x13a00  ; -> PLT:operator new(unsigned long) (_Znwm)
0x00ae78: orr      x8, x22, #1
0x00ae7c: add      x22, x0, x21
0x00ae80: stp      x21, x0, [x29, #-0x18]
0x00ae84: stur     x8, [x29, #-0x20]
0x00ae88: mov      x1, x19
0x00ae8c: mov      x2, x21
0x00ae90: bl       #0x13b70  ; -> PLT:memcpy
0x00ae94: adrp     x10, #0x5000
0x00ae98: add      x10, x10, #0x558  ; "jar:file://" @ 0x5558
0x00ae9c: mov      w9, #0x3a65
0x00aea0: mov      w8, #0x16
0x00aea4: movk     w9, #0x2f2f, lsl #16
0x00aea8: strb     wzr, [x22]
0x00aeac: ldr      x10, [x10]
0x00aeb0: strb     wzr, [sp, #0x24]
0x00aeb4: strb     w8, [sp, #0x18]
0x00aeb8: str      w9, [sp, #0x20]
0x00aebc: stur     x10, [sp, #0x19]
0x00aec0: mov      x0, sp
0x00aec4: sub      x1, x29, #0x20
0x00aec8: sub      x4, x29, #0x20
0x00aecc: mov      x2, xzr
0x00aed0: mov      w3, #0xb
0x00aed4: bl       #0x13b80  ; -> PLT:std::string::substr/ctor (_ZNSt4__n112basic_stringIcNS_11char_traitsIcEENS_9allocatorIcEEEC1ERKS5_mmRKS4_)
0x00aed8: ldrb     w8, [sp]
0x00aedc: ldr      x11, [sp, #8]
0x00aee0: ldrb     w10, [sp, #0x18]
0x00aee4: ldr      x12, [sp, #0x20]
0x00aee8: lsr      x9, x8, #1
0x00aeec: tst      w8, #1
0x00aef0: csel     x2, x9, x11, eq
0x00aef4: lsr      x11, x10, #1
0x00aef8: tst      w10, #1
0x00aefc: csel     x11, x11, x12, eq
0x00af00: cmp      x2, x11
0x00af04: b.ne     #0xaf7c
0x00af08: ldr      x21, [sp, #0x10]
0x00af0c: mov      x12, sp
0x00af10: ldr      x13, [sp, #0x28]
0x00af14: add      x11, sp, #0x18
0x00af18: orr      x12, x12, #1
0x00af1c: tst      w8, #1
0x00af20: orr      x11, x11, #1
0x00af24: csel     x0, x12, x21, eq
0x00af28: tst      w10, #1
0x00af2c: csel     x1, x11, x13, eq
0x00af30: tbnz     w8, #0, #0xaf8c
0x00af34: cbz      x2, #0xb00c
0x00af38: mov      x10, xzr
0x00af3c: sub      x9, x9, #1
0x00af40: mov      x11, sp
0x00af44: add      x12, x11, x10
0x00af48: ldrb     w21, [x1, x10]
0x00af4c: ldrb     w22, [x12, #1]
0x00af50: add      x12, x10, #1
0x00af54: cmp      w22, w21
0x00af58: ccmp     x9, x10, #4, eq
0x00af5c: mov      x10, x12
0x00af60: b.ne     #0xaf44
0x00af64: tbz      w8, #0, #0xaf70
0x00af68: ldr      x0, [sp, #0x10]
0x00af6c: bl       #0x139c0  ; -> PLT:operator delete(void*) (_ZdlPv)
0x00af70: cmp      w22, w21
0x00af74: b.ne     #0xafa4
0x00af78: b        #0xb00c  ; -> 0xb00c
0x00af7c: tbz      w8, #0, #0xafa4
0x00af80: ldr      x0, [sp, #0x10]
0x00af84: bl       #0x139c0  ; -> PLT:operator delete(void*) (_ZdlPv)
0x00af88: b        #0xafa4  ; -> 0xafa4
0x00af8c: cbz      x2, #0xb004
0x00af90: bl       #0x13b90  ; -> PLT:bcmp
0x00af94: mov      w22, w0
0x00af98: mov      x0, x21
0x00af9c: bl       #0x139c0  ; -> PLT:operator delete(void*) (_ZdlPv)
0x00afa0: cbz      w22, #0xb00c
0x00afa4: adrp     x3, #0x6000
0x00afa8: add      x3, x3, #0x8f  ; "AVProVideoLog" @ 0x608f
0x00afac: adrp     x4, #0x7000
0x00afb0: add      x4, x4, #0x909  ; "OpenURL URLSource: %{public}s" @ 0x7909
0x00afb4: mov      w0, wzr
0x00afb8: mov      w1, #3
0x00afbc: mov      w2, wzr
0x00afc0: mov      x5, x19
0x00afc4: bl       #0x13a40  ; -> PLT:OH_LOG_Print
0x00afc8: ldr      x0, [x20, #0xc0]
0x00afcc: mov      x1, x19
0x00afd0: bl       #0x13ba0  ; -> PLT:OH_AVPlayer_SetURLSource
0x00afd4: cbz      w0, #0xb1a0
0x00afd8: adrp     x3, #0x6000
0x00afdc: add      x3, x3, #0x8f  ; "AVProVideoLog" @ 0x608f
0x00afe0: adrp     x4, #0x6000
0x00afe4: add      x4, x4, #0xbc  ; "OH_AVPlayer_SetURLSource failed, %{public}s" @ 0x60bc
0x00afe8: mov      w0, wzr
0x00afec: mov      w1, #6
0x00aff0: mov      w2, wzr
0x00aff4: mov      x5, x19
0x00aff8: bl       #0x13a40  ; -> PLT:OH_LOG_Print
0x00affc: mov      w19, wzr
0x00b000: b        #0xb1b0  ; -> 0xb1b0
0x00b004: mov      x0, x21
0x00b008: bl       #0x139c0  ; -> PLT:operator delete(void*) (_ZdlPv)
0x00b00c: ldp      x9, x10, [x29, #-0x18]
0x00b010: sub      x11, x29, #0x20
0x00b014: ldurb    w8, [x29, #-0x20]
0x00b018: orr      x11, x11, #1
0x00b01c: lsr      x12, x8, #1
0x00b020: tst      w8, #1
0x00b024: csel     x8, x12, x9, eq
0x00b028: csel     x21, x11, x10, eq
0x00b02c: cmp      x8, #2
0x00b030: b.lt     #0xb120
0x00b034: add      x22, x21, x8
0x00b038: mov      w23, #0x2f21  ; 0x2f21 = '!','/'
0x00b03c: mov      x0, x21
0x00b040: sub      x2, x8, #1
0x00b044: mov      w1, #0x21
0x00b048: bl       #0x13bb0  ; -> PLT:memchr
0x00b04c: cbz      x0, #0xb120
0x00b050: ldrh     w8, [x0]
0x00b054: cmp      w8, w23
0x00b058: b.eq     #0xb070
0x00b05c: add      x0, x0, #1
0x00b060: sub      x8, x22, x0
0x00b064: cmp      x8, #2
0x00b068: b.ge     #0xb040
0x00b06c: b        #0xb120  ; -> 0xb120
0x00b070: cmp      x0, x22
0x00b074: b.eq     #0xb120
0x00b078: sub      x8, x0, x21
0x00b07c: cmn      x8, #1
0x00b080: b.eq     #0xb120
0x00b084: add      x2, x8, #2
0x00b088: mov      x0, sp
0x00b08c: sub      x1, x29, #0x20
0x00b090: sub      x4, x29, #0x20
0x00b094: mov      x3, #-1
0x00b098: mov      x21, sp
0x00b09c: bl       #0x13b80  ; -> PLT:std::string::substr/ctor (_ZNSt4__n112basic_stringIcNS_11char_traitsIcEENS_9allocatorIcEEEC1ERKS5_mmRKS4_)
0x00b0a0: ldrb     w8, [sp]
0x00b0a4: orr      x21, x21, #1
0x00b0a8: ldr      x9, [sp, #0x10]
0x00b0ac: tst      w8, #1
0x00b0b0: csel     x5, x21, x9, eq
0x00b0b4: adrp     x3, #0x6000
0x00b0b8: add      x3, x3, #0x8f  ; "AVProVideoLog" @ 0x608f
0x00b0bc: adrp     x4, #0x5000
0x00b0c0: add      x4, x4, #0xf1c  ; "OpenURL RawFile: %{public}s" @ 0x5f1c
0x00b0c4: mov      w0, wzr
0x00b0c8: mov      w1, #3
0x00b0cc: mov      w2, wzr
0x00b0d0: bl       #0x13a40  ; -> PLT:OH_LOG_Print
0x00b0d4: ldrb     w8, [sp]
0x00b0d8: adrp     x9, #0x16000
0x00b0dc: ldr      x10, [sp, #0x10]
0x00b0e0: tst      w8, #1
0x00b0e4: ldr      x0, [x9, #0xc70]
0x00b0e8: csel     x1, x21, x10, eq
0x00b0ec: bl       #0x13bc0  ; -> PLT:OH_ResourceManager_OpenRawFile64
0x00b0f0: cbz      x0, #0xb14c
0x00b0f4: add      x1, x20, #0xc8
0x00b0f8: bl       #0x13bd0  ; -> PLT:OH_ResourceManager_GetRawFileDescriptor64
0x00b0fc: tbz      w0, #0, #0xb158
0x00b100: ldp      x2, x3, [x20, #0xd0]
0x00b104: ldr      x0, [x20, #0xc0]
0x00b108: ldr      w1, [x20, #0xc8]
0x00b10c: bl       #0x13be0  ; -> PLT:OH_AVPlayer_SetFDSource
0x00b110: cbz      w0, #0xb214
0x00b114: adrp     x4, #0x7000
0x00b118: add      x4, x4, #0x31b  ; "OH_AVPlayer_SetFDSource failed, %{public}s" @ 0x731b
0x00b11c: b        #0xb160  ; -> 0xb160
0x00b120: adrp     x3, #0x6000
0x00b124: add      x3, x3, #0x8f  ; "AVProVideoLog" @ 0x608f
0x00b128: adrp     x4, #0x6000
0x00b12c: add      x4, x4, #0xe6a  ; "Url format invalid, %{public}s" @ 0x6e6a
0x00b130: mov      w0, wzr
0x00b134: mov      w1, #6
0x00b138: mov      w2, wzr
0x00b13c: mov      x5, x19
0x00b140: bl       #0x13a40  ; -> PLT:OH_LOG_Print
0x00b144: mov      w19, wzr
0x00b148: b        #0xb1b0  ; -> 0xb1b0
0x00b14c: adrp     x4, #0x5000
0x00b150: add      x4, x4, #0x8d4  ; "OpenRawFile64 failed, %{public}s" @ 0x58d4
0x00b154: b        #0xb160  ; -> 0xb160
0x00b158: adrp     x4, #0x6000
0x00b15c: add      x4, x4, #0x68a  ; "GetRawFileDescriptor64 failed, %{public}s" @ 0x668a
0x00b160: ldrb     w8, [sp]
0x00b164: ldr      x9, [sp, #0x10]
0x00b168: tst      w8, #1
0x00b16c: csel     x5, x21, x9, eq
0x00b170: adrp     x3, #0x6000
0x00b174: add      x3, x3, #0x8f  ; "AVProVideoLog" @ 0x608f
0x00b178: mov      w0, wzr
0x00b17c: mov      w1, #6
0x00b180: mov      w2, wzr
0x00b184: bl       #0x13a40  ; -> PLT:OH_LOG_Print
0x00b188: mov      w21, wzr
0x00b18c: ldrb     w8, [sp]
0x00b190: tbz      w8, #0, #0xb19c
0x00b194: ldr      x0, [sp, #0x10]
0x00b198: bl       #0x139c0  ; -> PLT:operator delete(void*) (_ZdlPv)
0x00b19c: tbz      w21, #0, #0xb204
0x00b1a0: add      x0, x20, #0x98
0x00b1a4: mov      x1, x19
0x00b1a8: bl       #0x13bf0  ; -> PLT:std::string::assign(char const*) (_ZNSt4__n112basic_stringIcNS_11char_traitsIcEENS_9allocatorIcEEE6assignEPKc)
0x00b1ac: mov      w19, #1
0x00b1b0: ldrb     w8, [sp, #0x18]
0x00b1b4: tbz      w8, #0, #0xb1c0
0x00b1b8: ldr      x0, [sp, #0x28]
0x00b1bc: bl       #0x139c0  ; -> PLT:operator delete(void*) (_ZdlPv)
0x00b1c0: ldurb    w8, [x29, #-0x20]
0x00b1c4: tbz      w8, #0, #0xb1d0
0x00b1c8: ldur     x0, [x29, #-0x10]
0x00b1cc: bl       #0x139c0  ; -> PLT:operator delete(void*) (_ZdlPv)
0x00b1d0: adrp     x8, #0x15000
0x00b1d4: ldr      x8, [x8, #0x5f0]
0x00b1d8: ldur     x9, [x29, #-8]
0x00b1dc: ldr      x8, [x8]
0x00b1e0: cmp      x8, x9
0x00b1e4: b.ne     #0xb22c
0x00b1e8: mov      w0, w19
0x00b1ec: ldr      x23, [sp, #0x60]
0x00b1f0: ldp      x20, x19, [sp, #0x80]
0x00b1f4: ldp      x22, x21, [sp, #0x70]
0x00b1f8: ldp      x29, x30, [sp, #0x50]
0x00b1fc: add      sp, sp, #0x90
0x00b200: ret      
0x00b204: mov      w19, wzr
0x00b208: ldrb     w8, [sp, #0x18]
0x00b20c: tbnz     w8, #0, #0xb1b8
0x00b210: b        #0xb1c0  ; -> 0xb1c0
0x00b214: mov      w21, #1
0x00b218: ldrb     w8, [sp]
0x00b21c: tbnz     w8, #0, #0xb194
0x00b220: b        #0xb19c  ; -> 0xb19c
0x00b224: sub      x0, x29, #0x20
0x00b228: bl       #0xcc54  ; -> 0xcc54
0x00b22c: bl       #0x13ab0  ; -> PLT:__stack_chk_fail
0x00b230: b        #0xb238  ; -> 0xb238
0x00b234: b        #0xb278  ; -> 0xb278
0x00b238: mov      x19, x0
0x00b23c: ldrb     w8, [sp]
0x00b240: tbnz     w8, #0, #0xb25c
0x00b244: ldrb     w8, [sp, #0x18]
0x00b248: tbnz     w8, #0, #0xb284
0x00b24c: ldurb    w8, [x29, #-0x20]
0x00b250: tbnz     w8, #0, #0xb294
0x00b254: mov      x0, x19
0x00b258: bl       #0x139b0  ; -> PLT:_Unwind_Resume
0x00b25c: ldr      x0, [sp, #0x10]
0x00b260: bl       #0x139c0  ; -> PLT:operator delete(void*) (_ZdlPv)
0x00b264: ldrb     w8, [sp, #0x18]
0x00b268: tbz      w8, #0, #0xb24c
0x00b26c: b        #0xb284  ; -> 0xb284
0x00b270: b        #0xb278  ; -> 0xb278
0x00b274: b        #0xb278  ; -> 0xb278
0x00b278: mov      x19, x0
0x00b27c: ldrb     w8, [sp, #0x18]
0x00b280: tbz      w8, #0, #0xb24c
0x00b284: ldr      x0, [sp, #0x28]
0x00b288: bl       #0x139c0  ; -> PLT:operator delete(void*) (_ZdlPv)
0x00b28c: ldurb    w8, [x29, #-0x20]
0x00b290: tbz      w8, #0, #0xb254
0x00b294: ldur     x0, [x29, #-0x10]
0x00b298: bl       #0x139c0  ; -> PLT:operator delete(void*) (_ZdlPv)
0x00b29c: mov      x0, x19
0x00b2a0: bl       #0x139b0  ; -> PLT:_Unwind_Resume
