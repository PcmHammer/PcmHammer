/*
 * SPDX-License-Identifier: GPL-3.0-only
 *
 * Open-source PowerPC VLE (MPC5674F / e200z7) CAN Read & Write Kernel
 * for ACDelco E98 ECM (GM 4 MiB CAN Diesel).
 *
 * Implements the native PCM Hammer kernel protocol:
 *   0x35       : Memory Read (block streaming with shadow/test region guard)
 *   0x3D 0x00  : Kernel Version (epoch + 0x98)
 *   0x3D 0x01  : Flash Chip ID (SIU_MIDR @ 0xC3F90004)
 *   0x3D 0x02  : Range CRC-32 (polynomial 0x04C11DB7, init 0, MSB-first)
 *   0x3D 0x04  : FlexCAN Status (ESR_L + ECR_L)
 *   0x3D 0x05  : Flash Sector Erase (C90FL_A / C90FL_B, >= 0x00010000 only)
 *   0x36       : Flash Block Write / Test Write (0x00 write, 0x44 test)
 *   0x20 / 0x11: ReturnToNormal / ECUReset (SIU_SRCR software reset)
 */

    .section .text.startup, "ax"
    .globl _start
    .type _start, @function

/* Hardware registers */
.equ FLEXCAN_A,     0xFFFC0000
.equ CAN_TIMER,     0x08
.equ CAN_ECR,       0x1C
.equ CAN_ESR,       0x20
.equ CAN_IMASK2,    0x24
.equ CAN_IMASK1,    0x28
.equ CAN_IFLAG2,    0x2C
.equ CAN_IFLAG1,    0x30
.equ CAN_MB0,       0x80
.equ CAN_MB8,       0x100

.equ C90FL_A,       0xC3F88000      /* Low + Mid flash array (0x000000..0x0FFFFF) */
.equ C90FL_B,       0xC3F8C000      /* High flash array      (0x100000..0x3FFFFF) */
.equ FLASH_MCR,     0x00
.equ FLASH_LML,     0x04
.equ FLASH_HBL,     0x08
.equ FLASH_SLL,     0x0C
.equ FLASH_LMS,     0x10
.equ FLASH_HBS,     0x14

.equ SIU_MIDR,      0xC3F90004
.equ SIU_SRCR,      0xC3F90010
.equ DSPI_A,        0xFFF90000
.equ DSPI_SR,       0x2C
.equ DSPI_RSER,     0x30
.equ DSPI_PUSHR,    0x34
.equ DSPI_POPR,     0x38
.equ FLASH_BIUCR,   0x1C

/* SRAM workspace (above kernel code, below stack) */
.equ RX_REASM,      0x40004000      /* 2 KiB ISO-TP multi-frame RX reassembly */
.equ RX_BUF,        0x40004800      /* 16-byte CAN RX frame buffer */
.equ TX_BUF,        0x40004810      /* 16-byte CAN TX frame buffer */
.equ WDG_STATE,     0x40004820      /* +0: last_tbl, +4: sbc_mode, +8: toggle_bit */
.equ SRAM_STACK,    0x40007F00      /* Initial stack pointer */

/* Kernel version metadata */
.equ KERNEL_EPOCH,  0x6B392A00
.equ PCM_TYPE_E98,  0x98

/*
 * Entry point (0x40000404)
 */
_start:
    wrteei  0
    e_lis   r1, SRAM_STACK@h
    e_ori   r1, r1, SRAM_STACK@l
    e_bl    wdg_init
    e_bl    flexcan_init

    /* Launch announce: 01 99 (DLC 2) on 0x7E8 */
    e_lis   r4, TX_BUF@h
    e_or2i  r4, TX_BUF@l
    e_li    r5, 0x01
    e_stb   r5, 0(r4)
    e_li    r5, 0x99
    e_stb   r5, 1(r4)
    e_li    r3, 2
    e_bl    can_tx_frame

poll_loop:
    e_bl    clear_wdg
    e_bl    can_poll_rx
    e_cmp16i r3, 0
    e_blt   poll_loop
    e_bl    handle_frame
    e_b     poll_loop

/*
 * 16-bit SPI exchange on DSPI_A (0xFFF90000), CONT=0, CTAS=1, PCS1=0x02 (0x1002).
 * Entry: r3 = 16-bit TX word. Returns: r3 = 16-bit RX word (or 0 on timeout).
 * Clobbers r3..r8.
 */
dspi_a_xfer16:
    e_lis   r8, DSPI_A@h
    e_ori   r8, r8, DSPI_A@l
    e_rlwinm r3, r3, 0, 16, 31
    e_lis   r4, 0x1002
    or      r3, r3, r4
    mfspr   r7, 284
    e_lis   r6, 0x0008              /* ~2 ms @ 256 MHz */

dspi_wait_tx:
    e_lwz   r4, DSPI_SR(r8)
    e_rlwinm r4, r4, 20, 28, 31     /* TXCTR */
    e_cmp16i r4, 4
    e_blt   dspi_push
    mfspr   r5, 284
    subf    r5, r7, r5
    cmplw   r5, r6
    e_ble   dspi_wait_tx
    e_li    r3, 0
    e_b     dspi_clear_sr

dspi_push:
    e_stw   r3, DSPI_PUSHR(r8)

dspi_wait_rx:
    e_lwz   r4, DSPI_SR(r8)
    e_rlwinm r4, r4, 0, 24, 27      /* RXCTR bits */
    e_cmp16i r4, 0
    e_bne   dspi_pop
    mfspr   r5, 284
    subf    r5, r7, r5
    cmplw   r5, r6
    e_ble   dspi_wait_rx
    e_li    r3, 0
    e_b     dspi_clear_sr

dspi_pop:
    e_lwz   r3, DSPI_POPR(r8)
    e_rlwinm r3, r3, 0, 16, 31

dspi_clear_sr:
    e_lis   r4, 0xFFFF
    e_stw   r4, DSPI_SR(r8)
    se_blr

/*
 * Send one E98 external SBC watchdog pulse over DSPI_A.
 * Entry: r3 = toggle bit (0 or 1). Clobbers r3..r8.
 */
sbc_wdg_pulse:
    e_stwu  r1, -16(r1)
    se_mflr r0
    e_stw   r0, 20(r1)
    e_lis   r4, WDG_STATE@h
    e_or2i  r4, WDG_STATE@l
    e_lwz   r5, 4(r4)               /* sbc_mode */
    e_cmp16i r5, 0
    e_bne   sbc_mode1
    e_cmp16i r3, 0
    e_bne   sbc_m0_t1
    e_li    r3, 0xDC00
    e_b     sbc_send
sbc_m0_t1:
    e_li    r3, 0xD401
    e_b     sbc_send
sbc_mode1:
    e_cmp16i r3, 0
    e_bne   sbc_m1_t1
    e_li    r3, 0xD600
    e_b     sbc_send
sbc_m1_t1:
    e_li    r3, 0xDE01
sbc_send:
    e_bl    dspi_a_xfer16
    e_lwz   r0, 20(r1)
    se_mtlr r0
    e_addi  r1, r1, 16
    se_blr

/*
 * Initialize Book-E watchdog clear and external DSPI_A SBC watchdog state.
 */
wdg_init:
    e_stwu  r1, -16(r1)
    se_mflr r0
    e_stw   r0, 20(r1)

    e_lis   r3, 0x8000
    mttsr   r3                      /* Clear TSR[ENW] */
    se_isync

    e_lis   r4, DSPI_A@h
    e_ori   r4, r4, DSPI_A@l
    e_lis   r5, 0xFFFF
    e_stw   r5, DSPI_SR(r4)
    e_li    r5, 0
    e_stw   r5, DSPI_RSER(r4)

    e_li    r3, 0
    e_bl    dspi_a_xfer16
    e_srwi  r3, r3, 15
    e_andi. r3, r3, 1               /* sbc_mode = rx16 >> 15 */

    e_lis   r4, WDG_STATE@h
    e_or2i  r4, WDG_STATE@l
    e_stw   r3, 4(r4)

    e_li    r3, 1
    e_bl    sbc_wdg_pulse
    e_li    r3, 0
    e_bl    sbc_wdg_pulse

    e_lis   r4, WDG_STATE@h
    e_or2i  r4, WDG_STATE@l
    e_li    r5, 0
    e_stw   r5, 8(r4)               /* toggle_bit = 0 */
    mfspr   r5, 284
    e_stw   r5, 0(r4)               /* last_tbl = now */

    e_lwz   r0, 20(r1)
    se_mtlr r0
    e_addi  r1, r1, 16
    se_blr

/*
 * Service both Book-E core Watchdog Timer and DSPI_A SBC watchdog (~1 ms rate-limited).
 * Caller-safe: preserves r3..r8 and lr.
 */
clear_wdg:
    e_stwu  r1, -48(r1)
    se_mflr r0
    e_stw   r0, 52(r1)
    e_stw   r3, 8(r1)
    e_stw   r4, 12(r1)
    e_stw   r5, 16(r1)
    e_stw   r6, 20(r1)
    e_stw   r7, 24(r1)
    e_stw   r8, 28(r1)

    e_lis   r4, WDG_STATE@h
    e_or2i  r4, WDG_STATE@l
    e_lwz   r5, 0(r4)               /* last_tbl */
    mfspr   r6, 284                 /* now */
    subf    r5, r5, r6              /* elapsed = now - last_tbl */
    e_lis   r7, 0x0003
    e_or2i  r7, 0xE800              /* 256000 ticks (~1 ms @ 256 MHz) */
    cmplw   r5, r7
    e_blt   clear_wdg_ret

    e_stw   r6, 0(r4)
    e_lis   r3, 0x8000
    mttsr   r3
    se_isync

    e_lwz   r3, 8(r4)
    e_andi. r3, r3, 1
    e_subfic r3, r3, 1              /* toggle ^= 1 */
    e_stw   r3, 8(r4)
    e_bl    sbc_wdg_pulse

clear_wdg_ret:
    e_lwz   r3, 8(r1)
    e_lwz   r4, 12(r1)
    e_lwz   r5, 16(r1)
    e_lwz   r6, 20(r1)
    e_lwz   r7, 24(r1)
    e_lwz   r8, 28(r1)
    e_lwz   r0, 52(r1)
    se_mtlr r0
    e_addi  r1, r1, 48
    se_blr

/*
 * Initialize FlexCAN A message buffers:
 *   MB0..MB7: RX EMPTY for standard ID 0x7E0
 *   MB8..MB63: INACTIVE (MB8 used for TX on 0x7E8)
 */
flexcan_init:
    e_lis   r9, FLEXCAN_A@h
    e_ori   r9, r9, FLEXCAN_A@l
    e_li    r10, 0
    e_stw   r10, CAN_IMASK2(r9)
    e_stw   r10, CAN_IMASK1(r9)
    e_li    r10, -1
    e_stw   r10, CAN_IFLAG2(r9)
    e_stw   r10, CAN_IFLAG1(r9)

    e_addi  r11, r9, CAN_MB0
    e_li    r8, 0                   /* MB index 0..63 */
flexcan_init_mb:
    e_li    r10, 0
    e_stw   r10, 0(r11)             /* CS = 0 (INACTIVE) */
    e_cmp16i r8, 8
    e_bge   flexcan_init_next
    e_lis   r10, 0x1F80             /* 0x7E0 << 18 */
    e_stw   r10, 4(r11)             /* ID */
    e_lis   r10, 0x0400             /* CODE = 4 (EMPTY RX) */
    e_stw   r10, 0(r11)
flexcan_init_next:
    e_addi  r11, r11, 16
    e_addi  r8, r8, 1
    e_cmp16i r8, 64
    e_blt   flexcan_init_mb
    se_blr

/*
 * Poll MB0..MB7 for an incoming CAN frame.
 * Returns r3 = -1 if none, or r3 = DLC (0..8) with data copied to RX_BUF.
 * Clobbers only r3..r12.
 */
can_poll_rx:
    e_lis   r9, FLEXCAN_A@h
    e_ori   r9, r9, FLEXCAN_A@l
    e_lwz   r4, CAN_IFLAG1(r9)
    e_andi. r4, r4, 0xFF
    e_bne   can_rx_found
    e_li    r3, -1
    se_blr

can_rx_found:
    e_li    r5, 0                   /* MB index */
    e_li    r6, 1                   /* bit mask 1 << mb */
can_rx_find_mb:
    se_mr   r7, r4
    se_and  r7, r6
    e_cmp16i r7, 0
    e_bne   can_rx_read
    e_addi  r5, r5, 1
    e_slwi  r6, r6, 1
    e_cmp16i r5, 8
    e_blt   can_rx_find_mb
    e_li    r3, -1
    se_blr

can_rx_read:
    e_slwi  r7, r5, 4
    e_addi  r7, r7, CAN_MB0
    add     r7, r9, r7              /* r7 = MB address */
    e_lwz   r8, 0(r7)               /* MB.CS */
    e_srwi  r3, r8, 16
    e_andi. r3, r3, 0x0F            /* DLC */
    e_cmp16i r3, 8
    e_ble   can_rx_dlc_ok
    e_li    r3, 8
can_rx_dlc_ok:
    e_lwz   r10, 8(r7)
    e_lwz   r11, 12(r7)
    e_lis   r12, RX_BUF@h
    e_ori   r12, r12, RX_BUF@l
    e_stw   r10, 0(r12)
    e_stw   r11, 4(r12)
    e_lwz   r10, CAN_TIMER(r9)      /* Read free-running timer to unlock MB */
    e_stw   r6, CAN_IFLAG1(r9)      /* W1C IFLAG1 bit */
    se_blr

/*
 * Transmit TX_BUF on MB8 with standard ID 0x7E8 and DLC in r3.
 */
can_tx_frame:
    e_stwu  r1, -16(r1)
    se_mflr r0
    e_stw   r0, 20(r1)

    e_lis   r9, FLEXCAN_A@h
    e_ori   r9, r9, FLEXCAN_A@l
    e_addi  r8, r9, CAN_MB8

    e_li    r4, 0
    e_stw   r4, 0(r8)               /* Deactivate MB8 */
    e_lis   r4, 0x1FA0              /* 0x7E8 << 18 */
    e_stw   r4, 4(r8)

    e_lis   r12, TX_BUF@h
    e_or2i  r12, TX_BUF@l
    e_lwz   r10, 0(r12)
    e_lwz   r11, 4(r12)
    e_stw   r10, 8(r8)
    e_stw   r11, 12(r8)

    e_li    r4, 0x0100
    e_stw   r4, CAN_IFLAG1(r9)      /* Clear MB8 TX flag */

    e_andi. r3, r3, 0x0F
    e_slwi  r5, r3, 16
    e_lis   r4, 0x0C00              /* CODE = 0xC (TRANSMIT ONCE) */
    or      r4, r4, r5
    e_stw   r4, 0(r8)

    e_lis   r5, 0x0010              /* Bounded wait (~1M polls) */
can_tx_wait:
    e_lwz   r4, CAN_IFLAG1(r9)
    e_andi. r4, r4, 0x0100
    e_bne   can_tx_done
    e_andi. r6, r5, 0xFF
    e_bne   can_tx_next
    e_bl    clear_wdg
can_tx_next:
    e_add16i r5, r5, -1
    e_cmp16i r5, 0
    e_bne   can_tx_wait

can_tx_done:
    e_li    r4, 0x0100
    e_stw   r4, CAN_IFLAG1(r9)

    e_lwz   r0, 20(r1)
    se_mtlr r0
    e_addi  r1, r1, 16
    se_blr

/*
 * Send 03 7F [sid] 78 (responsePending) during long flash operations.
 * Entry: r3 = service ID (e.g., 0x3D or 0x36).
 */
send_response_pending:
    e_stwu  r1, -16(r1)
    se_mflr r0
    e_stw   r0, 20(r1)
    e_lis   r4, TX_BUF@h
    e_or2i  r4, TX_BUF@l
    e_lis   r5, 0x037F
    e_slwi  r3, r3, 8
    e_or2i  r3, 0x0078
    or      r5, r5, r3
    e_stw   r5, 0(r4)
    e_li    r3, 4
    e_bl    can_tx_frame
    e_lwz   r0, 20(r1)
    se_mtlr r0
    e_addi  r1, r1, 16
    se_blr

/*
 * Read one flash byte at address r3, returning 0xFF for protected
 * MPC5674F shadow/test ranges [0x010400..0x010460) and [0x018400..0x018460).
 * Clobbers only r3..r5.
 */
read_flash_byte:
    e_lis   r4, 0x0001
    e_ori   r4, r4, 0x0400
    cmplw   r3, r4
    e_blt   read_flash_direct
    e_addi  r5, r4, 0x60            /* 0x00010460 */
    cmplw   r3, r5
    e_blt   read_flash_ff
    e_lis   r4, 0x0001
    e_ori   r4, r4, 0x8400
    cmplw   r3, r4
    e_blt   read_flash_direct
    e_addi  r5, r4, 0x60            /* 0x00018460 */
    cmplw   r3, r5
    e_bge   read_flash_direct
read_flash_ff:
    e_li    r3, 0xFF
    se_blr
read_flash_direct:
    e_lbz   r3, 0(r3)
    se_blr

/*
 * Software delay loop: r3 iterations, feeding watchdog every 16 steps.
 */
delay_loop:
    e_stwu  r1, -16(r1)
    se_mflr r0
    e_stw   r0, 20(r1)
    e_stw   r24, 8(r1)
    se_mr   r24, r3
delay_step:
    e_cmp16i r24, 0
    e_ble   delay_done
    e_andi. r4, r24, 0x0F
    e_bne   delay_next
    e_bl    clear_wdg
delay_next:
    e_add16i r24, r24, -1
    e_b     delay_step
delay_done:
    e_lwz   r24, 8(r1)
    e_lwz   r0, 20(r1)
    se_mtlr r0
    e_addi  r1, r1, 16
    se_blr

/*
 * Dispatch received CAN frame in RX_BUF (DLC in r3).
 */
handle_frame:
    e_stwu  r1, -48(r1)
    se_mflr r0
    e_stw   r0, 52(r1)
    e_stw   r24, 16(r1)
    e_stw   r25, 20(r1)
    e_stw   r26, 24(r1)
    e_stw   r27, 28(r1)
    e_stw   r28, 32(r1)
    e_stw   r29, 36(r1)
    e_stw   r30, 40(r1)

    e_lis   r24, RX_BUF@h
    e_ori   r24, r24, RX_BUF@l
    e_lbz   r4, 0(r24)              /* PCI byte */
    e_srwi  r5, r4, 4               /* PCI type */

    e_cmp16i r5, 0
    e_beq   handle_single_frame
    e_cmp16i r5, 1
    e_beq   handle_first_frame
    e_b     handle_done

/* ---- Single Frame (PCI 0) ---- */
handle_single_frame:
    e_lbz   r5, 1(r24)              /* Service ID */
    e_cmp16i r5, 0x35
    e_beq   cmd_read_mem
    e_cmp16i r5, 0x3D
    e_beq   cmd_mode_3d_sf
    e_cmp16i r5, 0x20
    e_beq   cmd_reset_20
    e_cmp16i r5, 0x11
    e_beq   cmd_reset_11
    e_b     handle_done

/* ---- 0x35: Memory Read ---- */
cmd_read_mem:
    /* r25 = 24-bit length (bytes 2..4), r26 = 24-bit addr (bytes 5..7) */
    e_lbz   r5, 2(r24)
    e_lbz   r6, 3(r24)
    e_lbz   r7, 4(r24)
    e_slwi  r5, r5, 16
    e_slwi  r6, r6, 8
    or      r25, r5, r6
    or      r25, r25, r7

    e_lbz   r5, 5(r24)
    e_lbz   r6, 6(r24)
    e_lbz   r7, 7(r24)
    e_slwi  r5, r5, 16
    e_slwi  r6, r6, 8
    or      r26, r5, r6
    or      r26, r26, r7

    /* Positive ack: 01 75 */
    e_lis   r27, TX_BUF@h
    e_or2i  r27, TX_BUF@l
    e_li    r5, 0x01
    e_stb   r5, 0(r27)
    e_li    r5, 0x75
    e_stb   r5, 1(r27)
    e_li    r3, 2
    e_bl    can_tx_frame

    e_li    r3, 10240
    e_bl    delay_loop

    /* First Frame: 1x xx 36 00 addr2 addr1 addr0 data0 (total = len + 5) */
    e_addi  r28, r25, 5
    e_srwi  r5, r28, 8
    e_andi. r5, r5, 0x0F
    e_ori   r5, r5, 0x10
    e_stb   r5, 0(r27)
    e_stb   r28, 1(r27)
    e_li    r5, 0x36
    e_stb   r5, 2(r27)
    e_li    r5, 0x00
    e_stb   r5, 3(r27)
    e_srwi  r5, r26, 16
    e_stb   r5, 4(r27)
    e_srwi  r5, r26, 8
    e_stb   r5, 5(r27)
    e_stb   r26, 6(r27)

    e_cmp16i r25, 0
    e_ble   read_ff_empty
    se_mr   r3, r26
    e_bl    read_flash_byte
    e_stb   r3, 7(r27)
    e_addi  r26, r26, 1
    e_add16i r25, r25, -1
    e_b     read_send_ff
read_ff_empty:
    e_li    r5, 0
    e_stb   r5, 7(r27)
read_send_ff:
    e_li    r3, 8
    e_bl    can_tx_frame

    /* Wait up to ~50 ms for ISO-TP Flow Control (0x30 ..) from tester */
    mfspr   r28, 284                /* Start timestamp (TBL) */
    e_li    r29, 0                  /* STmin default 0 */
read_wait_fc:
    e_bl    clear_wdg
    e_bl    can_poll_rx
    e_cmp16i r3, 0
    e_blt   read_fc_next
    e_lbz   r5, 0(r24)
    e_andi. r6, r5, 0xF0
    e_cmp16i r6, 0x30
    e_bne   read_fc_next
    e_lbz   r29, 2(r24)             /* Capture STmin */
    e_b     read_fc_done
read_fc_next:
    mfspr   r3, 284
    subf    r3, r28, r3
    e_lis   r4, 0x00C0              /* ~50 ms @ 256 MHz */
    cmplw   r3, r4
    e_blt   read_wait_fc
read_fc_done:
    e_li    r30, 0x21               /* CF sequence starts at 0x21 */

read_cf_loop:
    e_cmp16i r25, 0
    e_ble   handle_done
    e_bl    clear_wdg

    /* chunk = min(7, r25) */
    e_li    r28, 7
    cmpw    r25, r28
    e_bge   read_cf_chunk_ok
    se_mr   r28, r25
read_cf_chunk_ok:
    e_stb   r30, 0(r27)
    e_li    r8, 0
read_cf_byte:
    cmpw    r8, r28
    e_bge   read_cf_send
    add     r3, r26, r8
    e_bl    read_flash_byte
    e_addi  r9, r8, 1
    stbx    r3, r27, r9
    e_addi  r8, r8, 1
    e_b     read_cf_byte

read_cf_send:
    e_addi  r3, r28, 1              /* DLC = chunk + 1 */
    e_bl    can_tx_frame

    add     r26, r26, r28
    subf    r25, r28, r25           /* r25 -= r28 */
    e_addi  r30, r30, 1
    e_andi. r30, r30, 0x0F
    e_ori   r30, r30, 0x20

    /* Inter-frame spacing */
    e_li    r3, 2560
    e_cmp16i r29, 0
    e_beq   read_cf_delay
    e_cmp16i r29, 0x7F
    e_bgt   read_cf_delay
    e_li    r4, 5120
    /* Simple proportional delay when STmin > 0 */
    e_slwi  r3, r29, 10
    add     r3, r3, r4
read_cf_delay:
    e_bl    delay_loop
    e_b     read_cf_loop

/* ---- 0x3D Single-Frame Sub-functions ---- */
cmd_mode_3d_sf:
    e_lis   r27, TX_BUF@h
    e_or2i  r27, TX_BUF@l
    e_lbz   r5, 2(r24)              /* Sub-function */
    e_cmp16i r5, 0x00
    e_beq   cmd_3d_version
    e_cmp16i r5, 0x01
    e_beq   cmd_3d_flash_id
    e_cmp16i r5, 0x04
    e_beq   cmd_3d_can_status
    e_cmp16i r5, 0x05
    e_beq   cmd_3d_erase
    e_b     handle_done

/* 0x3D 0x00 -> 07 7D 00 [epoch:4] 98 (DLC 8) */
cmd_3d_version:
    e_li    r5, 0x07
    e_stb   r5, 0(r27)
    e_li    r5, 0x7D
    e_stb   r5, 1(r27)
    e_li    r5, 0x00
    e_stb   r5, 2(r27)
    e_lis   r6, KERNEL_EPOCH@h
    e_ori   r6, r6, KERNEL_EPOCH@l
    e_srwi  r5, r6, 24
    e_stb   r5, 3(r27)
    e_srwi  r5, r6, 16
    e_stb   r5, 4(r27)
    e_srwi  r5, r6, 8
    e_stb   r5, 5(r27)
    e_stb   r6, 6(r27)
    e_li    r5, PCM_TYPE_E98
    e_stb   r5, 7(r27)
    e_li    r3, 8
    e_bl    can_tx_frame
    e_b     handle_done

/* 0x3D 0x01 -> 06 7D 01 [SIU_MIDR:4] (DLC 7) */
cmd_3d_flash_id:
    e_lis   r9, SIU_MIDR@h
    e_ori   r9, r9, SIU_MIDR@l
    e_lwz   r6, 0(r9)
    e_li    r5, 0x06
    e_stb   r5, 0(r27)
    e_li    r5, 0x7D
    e_stb   r5, 1(r27)
    e_li    r5, 0x01
    e_stb   r5, 2(r27)
    e_srwi  r5, r6, 24
    e_stb   r5, 3(r27)
    e_srwi  r5, r6, 16
    e_stb   r5, 4(r27)
    e_srwi  r5, r6, 8
    e_stb   r5, 5(r27)
    e_stb   r6, 6(r27)
    e_li    r3, 7
    e_bl    can_tx_frame
    e_b     handle_done

/* 0x3D 0x04 -> 06 7D 04 [ESR_L:2] [ECR_L:2] (DLC 7) */
cmd_3d_can_status:
    e_lis   r9, FLEXCAN_A@h
    e_ori   r9, r9, FLEXCAN_A@l
    e_lhz   r6, 0x22(r9)            /* ESR low 16 bits */
    e_lhz   r7, 0x1E(r9)            /* ECR low 16 bits */
    e_li    r5, 0x06
    e_stb   r5, 0(r27)
    e_li    r5, 0x7D
    e_stb   r5, 1(r27)
    e_li    r5, 0x04
    e_stb   r5, 2(r27)
    e_srwi  r5, r6, 8
    e_stb   r5, 3(r27)
    e_stb   r6, 4(r27)
    e_srwi  r5, r7, 8
    e_stb   r5, 5(r27)
    e_stb   r7, 6(r27)
    e_li    r3, 7
    e_bl    can_tx_frame
    e_b     handle_done

/* 0x3D 0x05 [addr:3] -> 03 7D 05 [status] (DLC 4) */
cmd_3d_erase:
    e_lbz   r5, 3(r24)
    e_lbz   r6, 4(r24)
    e_lbz   r7, 5(r24)
    e_slwi  r5, r5, 16
    e_slwi  r6, r6, 8
    or      r3, r5, r6
    or      r3, r3, r7
    e_bl    flash_erase
    se_mr   r6, r3
    e_li    r5, 0x03
    e_stb   r5, 0(r27)
    e_li    r5, 0x7D
    e_stb   r5, 1(r27)
    e_li    r5, 0x05
    e_stb   r5, 2(r27)
    e_stb   r6, 3(r27)
    e_li    r3, 4
    e_bl    can_tx_frame
    e_b     handle_done

/* ---- 0x20 / 0x11: Software Reset ---- */
cmd_reset_20:
    e_li    r5, 0x60
    e_b     cmd_reset_common
cmd_reset_11:
    e_li    r5, 0x51
cmd_reset_common:
    e_lis   r27, TX_BUF@h
    e_or2i  r27, TX_BUF@l
    e_li    r6, 0x01
    e_stb   r6, 0(r27)
    e_stb   r5, 1(r27)
    e_li    r3, 2
    e_bl    can_tx_frame
    e_li    r3, 20480
    e_bl    delay_loop
    e_lis   r9, SIU_SRCR@h
    e_ori   r9, r9, SIU_SRCR@l
    e_lwz   r4, 0(r9)
    e_lis   r5, 0x8000
    or      r4, r4, r5
    e_stw   r4, 0(r9)
reset_spin:
    e_b     reset_spin

/* ---- First Frame (PCI 1) ---- */
handle_first_frame:
    e_andi. r5, r4, 0x0F
    e_slwi  r5, r5, 8
    e_lbz   r6, 1(r24)
    or      r25, r5, r6             /* r25 = total ISO-TP payload length */

    e_lbz   r5, 2(r24)              /* Service ID */
    e_cmp16i r5, 0x3D
    e_beq   cmd_mode_3d_ff
    e_cmp16i r5, 0x36
    e_beq   cmd_write_block
    e_b     handle_done

/* ---- 0x3D 0x02 [len:3] [addr:3] -> Range CRC-32 ---- */
cmd_mode_3d_ff:
    e_cmp16i r25, 8
    e_bne   handle_done
    e_lbz   r5, 3(r24)
    e_cmp16i r5, 0x02
    e_bne   handle_done

    se_mr   r3, r25
    e_bl    isotp_rx_rest
    e_cmp16i r3, 0
    e_bne   handle_done

    e_lis   r26, RX_REASM@h
    e_ori   r26, r26, RX_REASM@l

    /* length = buf[2..4] */
    e_lbz   r5, 2(r26)
    e_lbz   r6, 3(r26)
    e_lbz   r7, 4(r26)
    e_slwi  r5, r5, 16
    e_slwi  r6, r6, 8
    or      r27, r5, r6
    or      r27, r27, r7            /* r27 = length */

    /* address = buf[5..7] */
    e_lbz   r5, 5(r26)
    e_lbz   r6, 6(r26)
    e_lbz   r7, 7(r26)
    e_slwi  r5, r5, 16
    e_slwi  r6, r6, 8
    or      r28, r5, r6
    or      r28, r28, r7            /* r28 = address */

    e_li    r29, 0                  /* CRC remainder */
    e_lis   r30, 0x04C1
    e_or2i  r30, 0x1DB7        /* Polynomial 0x04C11DB7 */

crc_byte_loop:
    e_cmp16i r27, 0
    e_ble   crc_done
    e_andi. r5, r28, 0xFF
    e_bne   crc_no_wdg
    e_bl    clear_wdg
crc_no_wdg:
    se_mr   r3, r28
    e_bl    read_flash_byte
    e_slwi  r3, r3, 24
    xor     r29, r29, r3
    e_li    r8, 8
crc_bit_loop:
    e_lis   r9, 0x8000
    and     r10, r29, r9
    e_slwi  r29, r29, 1
    e_cmp16i r10, 0
    e_beq   crc_no_xor
    xor     r29, r29, r30
crc_no_xor:
    e_add16i r8, r8, -1
    e_cmp16i r8, 0
    e_bne   crc_bit_loop

    e_addi  r28, r28, 1
    e_add16i r27, r27, -1
    e_b     crc_byte_loop

crc_done:
    e_lis   r27, TX_BUF@h
    e_or2i  r27, TX_BUF@l
    e_li    r5, 0x06
    e_stb   r5, 0(r27)
    e_li    r5, 0x7D
    e_stb   r5, 1(r27)
    e_li    r5, 0x02
    e_stb   r5, 2(r27)
    e_srwi  r5, r29, 24
    e_stb   r5, 3(r27)
    e_srwi  r5, r29, 16
    e_stb   r5, 4(r27)
    e_srwi  r5, r29, 8
    e_stb   r5, 5(r27)
    e_stb   r29, 6(r27)
    e_li    r3, 7
    e_bl    can_tx_frame
    e_b     handle_done

/* ---- 0x36 [copyType] [len:2] [addr:3] [data...] [sum:2] -> Write Flash Block ---- */
cmd_write_block:
    e_cmp16i r25, 9
    e_blt   write_nrc_31
    e_cmp16i r25, 0x0800
    e_bgt   write_nrc_31

    se_mr   r3, r25
    e_bl    isotp_rx_rest
    e_cmp16i r3, 0
    e_bne   write_nrc_31

    e_lis   r26, RX_REASM@h
    e_ori   r26, r26, RX_REASM@l

    e_lbz   r27, 1(r26)             /* copyType (0x00 = copy, 0x44 = test) */
    e_lbz   r5, 2(r26)
    e_lbz   r6, 3(r26)
    e_slwi  r5, r5, 8
    or      r28, r5, r6             /* r28 = data length */

    /* Validate 7 + len + 2 <= total_len */
    e_addi  r5, r28, 9
    cmpw    r5, r25
    e_bgt   write_nrc_31

    /* addr = buf[4..6] */
    e_lbz   r5, 4(r26)
    e_lbz   r6, 5(r26)
    e_lbz   r7, 6(r26)
    e_slwi  r5, r5, 16
    e_slwi  r6, r6, 8
    or      r29, r5, r6
    or      r29, r29, r7            /* r29 = flash address */

    /* Verify trailing 16-bit unsigned sum over data[0..len-1] */
    e_li    r7, 0                   /* computed sum */
    e_li    r8, 0                   /* index */
    e_addi  r9, r26, 7              /* data start */
write_sum_loop:
    cmpw    r8, r28
    e_bge   write_sum_done
    lbzx    r10, r9, r8
    add     r7, r7, r10
    e_addi  r8, r8, 1
    e_b     write_sum_loop
write_sum_done:
    e_rlwinm r7, r7, 0, 16, 31
    add     r10, r9, r28            /* pointer to sum[2] */
    e_lbz   r11, 0(r10)
    e_lbz   r12, 1(r10)
    e_slwi  r11, r11, 8
    or      r11, r11, r12
    cmpw    r7, r11
    e_bne   write_nrc_31

    /* TestWrite (0x44) -> ack 0x76 without touching flash */
    e_cmp16i r27, 0x44
    e_beq   write_ack_76

    /* Normal Write (0x00) */
    e_cmp16i r27, 0x00
    e_bne   write_nrc_31

    se_mr   r3, r29                 /* flash address */
    or      r4, r9, r9              /* SRAM source */
    se_mr   r5, r28                 /* length */
    e_bl    flash_program
    e_cmp16i r3, 0
    e_bne   write_nrc_72

write_ack_76:
    e_lis   r27, TX_BUF@h
    e_or2i  r27, TX_BUF@l
    e_li    r5, 0x01
    e_stb   r5, 0(r27)
    e_li    r5, 0x76
    e_stb   r5, 1(r27)
    e_li    r3, 2
    e_bl    can_tx_frame
    e_b     handle_done

write_nrc_31:
    e_li    r6, 0x31
    e_b     write_nrc_send
write_nrc_72:
    e_li    r6, 0x72
write_nrc_send:
    e_lis   r27, TX_BUF@h
    e_or2i  r27, TX_BUF@l
    e_li    r5, 0x03
    e_stb   r5, 0(r27)
    e_li    r5, 0x7F
    e_stb   r5, 1(r27)
    e_li    r5, 0x36
    e_stb   r5, 2(r27)
    e_stb   r6, 3(r27)
    e_li    r3, 4
    e_bl    can_tx_frame

handle_done:
    e_lwz   r24, 16(r1)
    e_lwz   r25, 20(r1)
    e_lwz   r26, 24(r1)
    e_lwz   r27, 28(r1)
    e_lwz   r28, 32(r1)
    e_lwz   r29, 36(r1)
    e_lwz   r30, 40(r1)
    e_lwz   r0, 52(r1)
    se_mtlr r0
    e_addi  r1, r1, 48
    se_blr

/*
 * Receive rest of ISO-TP multi-frame message into RX_REASM.
 * On entry: RX_BUF has the First Frame; r3 = total payload length.
 * Returns r3 = 0 on success, 1 on timeout or sequence error.
 */
isotp_rx_rest:
    e_stwu  r1, -32(r1)
    se_mflr r0
    e_stw   r0, 36(r1)
    e_stw   r24, 8(r1)
    e_stw   r25, 12(r1)
    e_stw   r26, 16(r1)
    e_stw   r27, 20(r1)
    e_stw   r28, 24(r1)

    se_mr   r24, r3                 /* total_len */
    e_lis   r25, RX_REASM@h
    e_ori   r25, r25, RX_REASM@l
    e_lis   r26, RX_BUF@h
    e_ori   r26, r26, RX_BUF@l

    /* Copy first 6 bytes from RX_BUF[2..7] to RX_REASM[0..5] */
    e_li    r27, 0                  /* received count */
isotp_ff_copy:
    e_cmp16i r27, 6
    e_bge   isotp_send_fc
    cmpw    r27, r24
    e_bge   isotp_send_fc
    e_addi  r5, r27, 2
    lbzx    r6, r26, r5
    stbx    r6, r25, r27
    e_addi  r27, r27, 1
    e_b     isotp_ff_copy

isotp_send_fc:
    /* Send Flow Control: 30 00 00 (DLC 3) */
    e_lis   r4, TX_BUF@h
    e_or2i  r4, TX_BUF@l
    e_li    r5, 0x30
    e_stb   r5, 0(r4)
    e_li    r5, 0x00
    e_stb   r5, 1(r4)
    e_stb   r5, 2(r4)
    e_li    r3, 3
    e_bl    can_tx_frame

    e_li    r28, 0x01               /* expected CF low nibble (0x21) */
isotp_cf_outer:
    cmpw    r27, r24
    e_bge   isotp_rx_ok

    e_lis   r5, 0x0010              /* Timeout (~1M polls) */
isotp_cf_poll:
    e_andi. r6, r5, 0xFF
    e_bne   isotp_cf_try
    e_bl    clear_wdg
isotp_cf_try:
    /* Save r5 in r4? Wait: can_poll_rx clobbers r3..r12, so keep timeout on stack or r29 */
    e_stw   r5, 28(r1)
    e_bl    can_poll_rx
    e_lwz   r5, 28(r1)
    e_cmp16i r3, 0
    e_bge   isotp_cf_got_frame
isotp_cf_next_poll:
    e_add16i r5, r5, -1
    e_cmp16i r5, 0
    e_bne   isotp_cf_poll
    e_b     isotp_rx_err

isotp_cf_got_frame:
    /* Must be CF (0x2n) with expected sequence nibble */
    e_lbz   r6, 0(r26)
    e_andi. r7, r6, 0xF0
    e_cmp16i r7, 0x20
    e_bne   isotp_cf_next_poll      /* Ignore non-CF frame */
    e_andi. r7, r6, 0x0F
    cmpw    r7, r28
    e_bne   isotp_rx_err

    e_add16i r3, r3, -1             /* available payload bytes = dlc - 1 */
    e_cmp16i r3, 0
    e_ble   isotp_rx_err
    e_li    r8, 0
isotp_cf_copy:
    cmpw    r8, r3
    e_bge   isotp_cf_next
    cmpw    r27, r24
    e_bge   isotp_cf_next
    e_addi  r9, r8, 1
    lbzx    r10, r26, r9
    stbx    r10, r25, r27
    e_addi  r8, r8, 1
    e_addi  r27, r27, 1
    e_b     isotp_cf_copy

isotp_cf_next:
    e_addi  r28, r28, 1
    e_andi. r28, r28, 0x0F
    e_b     isotp_cf_outer

isotp_rx_ok:
    e_li    r3, 0
    e_b     isotp_rx_ret
isotp_rx_err:
    e_li    r3, 1
isotp_rx_ret:
    e_lwz   r24, 8(r1)
    e_lwz   r25, 12(r1)
    e_lwz   r26, 16(r1)
    e_lwz   r27, 20(r1)
    e_lwz   r28, 24(r1)
    e_lwz   r0, 36(r1)
    se_mtlr r0
    e_addi  r1, r1, 32
    se_blr

/*
 * Enable (r3 != 0) or disable (r3 == 0) TLB1 write access (MAS3[SW|UW] = 0x0C)
 * across bootloader TLB1 entries 32..56. Clobbers r3..r7.
 */
tlb_flash_set_write:
    e_li    r4, 32
    e_lis   r6, 0x1000
tlb_loop:
    e_slwi  r5, r4, 16
    or      r5, r5, r6              /* MAS0 = 0x10000000 | (idx << 16) */
    mtspr   624, r5
    tlbre
    mfspr   r7, 627                 /* MAS3 */
    e_cmp16i r3, 0
    e_beq   tlb_clr
    e_ori   r7, r7, 0x0C
    e_b     tlb_write
tlb_clr:
    e_rlwinm r7, r7, 0, 30, 27
tlb_write:
    mtspr   627, r7
    tlbwe
    se_isync
    e_addi  r4, r4, 1
    e_cmp16i r4, 56
    e_ble   tlb_loop
    se_blr

/*
 * Flush and invalidate L1 Data (L1FINV0, 2 ways x 128 sets) and
 * L1 Instruction (L1FINV1, 4 ways x 128 sets) caches.
 * Clobbers r5..r8.
 */
cache_flush_inv:
    e_lis   r5, 0x0200              /* L1D way 0 base */
    e_lis   r6, 0x0100              /* way stride */
    e_li    r7, 0
cfi_d_way:
    e_li    r8, 128
cfi_d_set:
    mtspr   1016, r5                /* L1FINV0 */
    e_addi  r5, r5, 32
    e_add16i r8, r8, -1
    e_cmp16i r8, 0
    e_bne   cfi_d_set
    add     r5, r5, r6
    e_add16i r5, r5, -4096
    e_addi  r7, r7, 1
    e_cmp16i r7, 2
    e_blt   cfi_d_way

    e_lis   r5, 0x0000              /* L1I way 0 base */
    e_li    r7, 0
cfi_i_way:
    e_li    r8, 128
cfi_i_set:
    mtspr   959, r5                 /* L1FINV1 */
    e_addi  r5, r5, 32
    e_add16i r8, r8, -1
    e_cmp16i r8, 0
    e_bne   cfi_i_set
    add     r5, r5, r6
    e_add16i r5, r5, -4096
    e_addi  r7, r7, 1
    e_cmp16i r7, 4
    e_blt   cfi_i_way

    msync
    se_isync
    se_blr

/*
 * Unlock one C90FL controller in r3 with LML/SLL mask in r4 and HBL mask in r5.
 * Clobbers r9, r10.
 */
flash_unlock_ctrl:
    e_lis   r9, 0xA1A1
    e_or2i  r9, 0x1111
    e_stw   r9, FLASH_LML(r3)
    e_stw   r4, FLASH_LML(r3)

    e_lis   r9, 0xC3C3
    e_or2i  r9, 0x3333
    e_stw   r9, FLASH_SLL(r3)
    e_stw   r4, FLASH_SLL(r3)

    e_lis   r9, 0xB2B2
    e_or2i  r9, 0x2222
    e_stw   r9, FLASH_HBL(r3)
    e_stw   r5, FLASH_HBL(r3)

    msync
    se_isync
    se_blr

/*
 * Re-lock all low, mid, secondary, and high blocks on BOTH C90FL_A and C90FL_B.
 * Clobbers r3..r6, r9, r10.
 */
flash_relock_all:
    e_stwu  r1, -16(r1)
    se_mflr r0
    e_stw   r0, 20(r1)

    e_lis   r4, 0x0013
    e_or2i  r4, 0x03FF              /* SLOCK + M0..M1 + L0..L9 */
    e_li    r5, 0x003F              /* H0..H5 */

    e_lis   r3, C90FL_A@h
    e_ori   r3, r3, C90FL_A@l
    e_bl    flash_unlock_ctrl

    e_lis   r3, C90FL_B@h
    e_ori   r3, r3, C90FL_B@l
    e_bl    flash_unlock_ctrl

    e_lwz   r0, 20(r1)
    se_mtlr r0
    e_addi  r1, r1, 16
    se_blr

/*
 * Execute erase interlock + EHV + wait + clear EHV/ERS on controller in r3,
 * using interlock address in r4. Assumes ERS and LMS/HBS are already set.
 * Returns r3 = 0 on success (PEG=1), 1 on failure or timeout.
 */
flash_erase_run_bank:
    e_stwu  r1, -32(r1)
    se_mflr r0
    e_stw   r0, 36(r1)
    e_stw   r24, 8(r1)
    e_stw   r25, 12(r1)
    e_stw   r26, 16(r1)
    e_stw   r27, 20(r1)

    se_mr   r24, r3                 /* controller */
    se_mr   r25, r4                 /* interlock address */

    /* Erase interlock write + cache flush */
    e_li    r5, -1
    e_stw   r5, 0(r25)
    msync
    e_bl    cache_flush_inv

    /* MCR[EHV] = 1 (0x01) */
    e_lwz   r5, FLASH_MCR(r24)
    e_ori   r5, r5, 0x01
    e_stw   r5, FLASH_MCR(r24)
    msync

    mfspr   r26, 284                /* start TBL (10 s timeout) */
    se_mr   r27, r26                /* last responsePending TBL */

erase_bank_wait:
    e_bl    clear_wdg
    e_lwz   r5, FLASH_MCR(r24)
    e_andi. r6, r5, 0x0400          /* DONE bit */
    e_bne   erase_bank_done

    mfspr   r6, 284
    subf    r7, r26, r6
    e_lis   r8, 0x9896
    e_or2i  r8, 0x8000              /* 2,560,000,000 ticks (~10 s @ 256 MHz) */
    cmplw   r7, r8
    e_bgt   erase_bank_timeout

    subf    r7, r27, r6
    e_lis   r8, 0x0300              /* ~200 ms @ 256 MHz */
    cmplw   r7, r8
    e_blt   erase_bank_wait

    se_mr   r27, r6
    e_li    r3, 0x3D
    e_bl    send_response_pending
    e_b     erase_bank_wait

erase_bank_timeout:
    e_li    r25, 0                  /* fail (PEG=0 equivalent) */
    e_b     erase_bank_clr
erase_bank_done:
    e_andi. r25, r5, 0x0200         /* PEG bit */
erase_bank_clr:
    e_lwz   r5, FLASH_MCR(r24)
    e_li    r6, 0x01
    andc    r5, r5, r6
    e_stw   r5, FLASH_MCR(r24)      /* Clear EHV */
    msync
    e_lwz   r5, FLASH_MCR(r24)
    e_li    r6, 0x04
    andc    r5, r5, r6
    e_stw   r5, FLASH_MCR(r24)      /* Clear ERS */
    msync

    e_li    r3, 0
    e_cmp16i r25, 0
    e_bne   erase_bank_ret
    e_li    r3, 1
erase_bank_ret:
    e_lwz   r24, 8(r1)
    e_lwz   r25, 12(r1)
    e_lwz   r26, 16(r1)
    e_lwz   r27, 20(r1)
    e_lwz   r0, 36(r1)
    se_mtlr r0
    e_addi  r1, r1, 32
    se_blr

/*
 * Erase the MPC5674F C90FL sector containing address in r3.
 * Returns r3: 0 = success, 1 = erase failure (PEG=0), 2 = protected / out of range.
 */
flash_erase:
    e_stwu  r1, -48(r1)
    se_mflr r0
    e_stw   r0, 52(r1)
    e_stw   r24, 16(r1)
    e_stw   r25, 20(r1)
    e_stw   r26, 24(r1)
    e_stw   r27, 28(r1)
    e_stw   r28, 32(r1)
    e_stw   r29, 36(r1)

    se_mr   r24, r3                 /* r24 = target address */

    /* Hard guardrail: allow only 0x00010000 .. 0x003FFFFF (keep L0..L3 boot locked) */
    e_lis   r5, 0x0001
    cmplw   r24, r5
    e_blt   erase_bad_addr
    e_lis   r5, 0x0040
    cmplw   r24, r5
    e_bge   erase_bad_addr

    e_li    r3, 1
    e_bl    tlb_flash_set_write

    /* Split High array H0..H5 (>= 0x00100000) vs Low/Mid (< 0x00100000) */
    e_lis   r5, 0x0010
    cmplw   r24, r5
    e_bge   erase_high_array

    /* 0x010000..0x01FFFF -> C90FL_A L4..L7 (16 KiB each, bits 4..7) */
    e_lis   r5, 0x0002
    cmplw   r24, r5
    e_bge   erase_chk_l8
    e_lis   r25, C90FL_A@h
    e_ori   r25, r25, C90FL_A@l
    e_srwi  r6, r24, 14             /* idx = 4..7 */
    e_li    r7, 1
    slw     r26, r7, r6             /* sel = 1 << idx (0x0010..0x0080) */
    nor     r4, r26, r26            /* ~sel: unlock only this 16 KiB block, keep L0..L3 + SLOCK locked */
    e_rlwinm r27, r24, 0, 0, 17     /* r24 & ~0x3FFF (16 KiB aligned sector base) */
    e_b     erase_single_bank

erase_chk_l8:
    /* 0x020000..0x02FFFF -> C90FL_A L8 (64 KiB) */
    e_lis   r5, 0x0003
    cmplw   r24, r5
    e_bge   erase_chk_l9
    e_lis   r25, C90FL_A@h
    e_ori   r25, r25, C90FL_A@l
    e_lis   r4, 0xFFFF
    e_or2i  r4, 0xFEFF
    e_li    r26, 0x0100
    e_lis   r27, 0x0002
    e_b     erase_single_bank

erase_chk_l9:
    /* 0x030000..0x03FFFF -> C90FL_A L9 (64 KiB) */
    e_lis   r5, 0x0004
    cmplw   r24, r5
    e_bge   erase_chk_m0
    e_lis   r25, C90FL_A@h
    e_ori   r25, r25, C90FL_A@l
    e_lis   r4, 0xFFFF
    e_or2i  r4, 0xFDFF
    e_li    r26, 0x0200
    e_lis   r27, 0x0003
    e_b     erase_single_bank

erase_chk_m0:
    /* 0x040000..0x05FFFF -> C90FL_A M0 (128 KiB) */
    e_lis   r5, 0x0006
    cmplw   r24, r5
    e_bge   erase_chk_m1
    e_lis   r25, C90FL_A@h
    e_ori   r25, r25, C90FL_A@l
    e_lis   r4, 0xFFFE
    e_or2i  r4, 0xFFFF
    e_lis   r26, 0x0001
    e_lis   r27, 0x0004
    e_b     erase_single_bank

erase_chk_m1:
    /* 0x060000..0x07FFFF -> C90FL_A M1 (128 KiB) */
    e_lis   r5, 0x0008
    cmplw   r24, r5
    e_bge   erase_chk_b_l0
    e_lis   r25, C90FL_A@h
    e_ori   r25, r25, C90FL_A@l
    e_lis   r4, 0xFFFD
    e_or2i  r4, 0xFFFF
    e_lis   r26, 0x0002
    e_lis   r27, 0x0006
    e_b     erase_single_bank

erase_chk_b_l0:
    /* 0x080000..0x0BFFFF -> C90FL_B L0 (256 KiB) */
    e_lis   r5, 0x000C
    cmplw   r24, r5
    e_bge   erase_b_m0
    e_lis   r25, C90FL_B@h
    e_ori   r25, r25, C90FL_B@l
    e_lis   r4, 0xFFFF
    e_or2i  r4, 0xFFFE
    e_li    r26, 0x0001
    e_lis   r27, 0x0008
    e_b     erase_single_bank

erase_b_m0:
    /* 0x0C0000..0x0FFFFF -> C90FL_B M0 (256 KiB) */
    e_lis   r25, C90FL_B@h
    e_ori   r25, r25, C90FL_B@l
    e_lis   r4, 0xFFFE
    e_or2i  r4, 0xFFFF
    e_lis   r26, 0x0001
    e_lis   r27, 0x000C

erase_single_bank:
    se_mr   r3, r25
    e_li    r5, 0x003F              /* Keep H0..H5 locked */
    e_bl    flash_unlock_ctrl

    e_li    r5, 0
    e_stw   r5, FLASH_HBS(r25)
    e_stw   r26, FLASH_LMS(r25)
    msync

    e_lwz   r5, FLASH_MCR(r25)
    e_ori   r5, r5, 0x04            /* ERS = 1 */
    e_stw   r5, FLASH_MCR(r25)
    msync

    se_mr   r3, r25
    se_mr   r4, r27
    e_bl    flash_erase_run_bank
    se_mr   r28, r3                 /* status */

    e_li    r5, 0
    e_stw   r5, FLASH_LMS(r25)
    e_stw   r5, FLASH_HBS(r25)
    msync
    e_b     erase_finish_all

erase_high_array:
    /* Interleaved H0..H5 (512 KiB each) across C90FL_A (+0x00) and C90FL_B (+0x10) */
    e_lis   r5, 0x0010
    subf    r6, r5, r24
    e_srwi  r6, r6, 19              /* idx = (addr - 0x100000) >> 19 */
    e_li    r7, 1
    slw     r26, r7, r6             /* sel = 1 << idx */
    e_slwi  r7, r6, 19
    add     r27, r5, r7             /* sector base address */

    e_lis   r25, C90FL_A@h
    e_ori   r25, r25, C90FL_A@l
    e_lis   r29, C90FL_B@h
    e_ori   r29, r29, C90FL_B@l

    /* Unlock target Hx in HBL (~sel & 0x3F) on BOTH C90FL_A and C90FL_B */
    e_lis   r4, 0x0013
    e_or2i  r4, 0x03FF              /* Keep SLOCK + M0..M1 + L0..L9 locked */
    e_li    r5, 0x003F
    andc    r5, r5, r26             /* ~sel & 0x3F */

    se_mr   r3, r25
    e_bl    flash_unlock_ctrl
    se_mr   r3, r29
    e_bl    flash_unlock_ctrl

    /* Select HBS and set MCR[ERS]=1 on BOTH controllers */
    e_li    r5, 0
    e_stw   r5, FLASH_LMS(r25)
    e_stw   r5, FLASH_LMS(r29)
    e_stw   r26, FLASH_HBS(r25)
    e_stw   r26, FLASH_HBS(r29)
    msync

    e_lwz   r5, FLASH_MCR(r25)
    e_ori   r5, r5, 0x04
    e_stw   r5, FLASH_MCR(r25)
    e_lwz   r5, FLASH_MCR(r29)
    e_ori   r5, r5, 0x04
    e_stw   r5, FLASH_MCR(r29)
    msync

    /* Erase C90FL_A half (interlock at base + 0x00) */
    se_mr   r3, r25
    se_mr   r4, r27
    e_bl    flash_erase_run_bank
    se_mr   r28, r3

    /* Erase C90FL_B half (interlock at base + 0x10) */
    se_mr   r3, r29
    e_addi  r4, r27, 0x10
    e_bl    flash_erase_run_bank
    or      r28, r28, r3

    /* Normalize status to 0 or 1 */
    e_cmp16i r28, 0
    e_beq   erase_high_clr
    e_li    r28, 1
erase_high_clr:
    e_li    r5, 0
    e_stw   r5, FLASH_LMS(r25)
    e_stw   r5, FLASH_HBS(r25)
    e_stw   r5, FLASH_LMS(r29)
    e_stw   r5, FLASH_HBS(r29)
    msync

erase_finish_all:
    e_bl    flash_relock_all
    e_bl    cache_flush_inv
    e_li    r3, 0
    e_bl    tlb_flash_set_write
    se_mr   r3, r28
    e_b     erase_ret

erase_bad_addr:
    e_li    r3, 2

erase_ret:
    e_lwz   r24, 16(r1)
    e_lwz   r25, 20(r1)
    e_lwz   r26, 24(r1)
    e_lwz   r27, 28(r1)
    e_lwz   r28, 32(r1)
    e_lwz   r29, 36(r1)
    e_lwz   r0, 52(r1)
    se_mtlr r0
    e_addi  r1, r1, 48
    se_blr

/*
 * Program len bytes (r5) from SRAM src (r4) into flash dst (r3).
 * Both dst and len must be 16-byte aligned and within [0x00010000, 0x00400000).
 * Uses dual-controller C90FL_A + C90FL_B sequence with BIU buffer disable & TLB write enable.
 * Returns r3: 0 = success, 1 = program failure (PEG=0), 2 = invalid/protected args.
 */
flash_program:
    e_stwu  r1, -64(r1)
    se_mflr r0
    e_stw   r0, 68(r1)
    e_stw   r24, 16(r1)
    e_stw   r25, 20(r1)
    e_stw   r26, 24(r1)
    e_stw   r27, 28(r1)
    e_stw   r28, 32(r1)
    e_stw   r29, 36(r1)
    e_stw   r30, 40(r1)
    e_stw   r31, 44(r1)

    se_mr   r24, r3                 /* dst */
    se_mr   r25, r4                 /* src */
    se_mr   r26, r5                 /* len */

    /* Hard guardrail: 0x00010000 <= dst, dst + len <= 0x00400000 (keep L0..L3 boot locked) */
    e_lis   r6, 0x0001
    cmplw   r24, r6
    e_blt   prog_bad_args
    e_lis   r6, 0x0040
    cmplw   r24, r6
    e_bge   prog_bad_args
    add     r7, r24, r26
    cmplw   r7, r24
    e_blt   prog_bad_args
    cmplw   r7, r6
    e_bgt   prog_bad_args

    /* Require 16-byte page alignment on address and length */
    e_andi. r6, r24, 0x0F
    e_bne   prog_bad_args
    e_andi. r6, r26, 0x0F
    e_bne   prog_bad_args

    e_li    r3, 1
    e_bl    tlb_flash_set_write

    e_lis   r27, C90FL_A@h
    e_ori   r27, r27, C90FL_A@l
    e_lis   r28, C90FL_B@h
    e_ori   r28, r28, C90FL_B@l

    /* Unlock >= 0x00010000 on C90FL_A (keep SLOCK + L0..L3 0x0010000F locked!) and C90FL_B */
    se_mr   r3, r27
    e_lis   r4, 0x0010
    e_or2i  r4, 0x000F
    e_li    r5, 0
    e_bl    flash_unlock_ctrl

    se_mr   r3, r28
    e_lis   r4, 0x0010
    e_or2i  r4, 0x0000
    e_li    r5, 0
    e_bl    flash_unlock_ctrl

    /* Save and clear FLASH_BIUCR[0] on both controllers */
    e_lwz   r5, FLASH_BIUCR(r27)
    e_andi. r29, r5, 0x01
    e_li    r6, 0x01
    andc    r5, r5, r6
    e_stw   r5, FLASH_BIUCR(r27)

    e_lwz   r5, FLASH_BIUCR(r28)
    e_andi. r30, r5, 0x01
    andc    r5, r5, r6
    e_stw   r5, FLASH_BIUCR(r28)
    msync

    /* Clear ERS (0x04) and set PGM (0x10) on BOTH controllers */
    e_li    r6, 0x04
    e_lwz   r5, FLASH_MCR(r27)
    andc    r5, r5, r6
    e_ori   r5, r5, 0x10
    e_stw   r5, FLASH_MCR(r27)

    e_lwz   r5, FLASH_MCR(r28)
    andc    r5, r5, r6
    e_ori   r5, r5, 0x10
    e_stw   r5, FLASH_MCR(r28)
    msync

    mfspr   r5, 284
    e_stw   r5, 8(r1)               /* last responsePending TBL */

prog_page_loop:
    e_cmp16i r26, 0
    e_ble   prog_ok

    e_bl    clear_wdg

    /* Program interlock writes: two 64-bit half-pages with se_isync + msync */
    e_li    r31, 0
prog_word_loop:
    e_cmp16i r31, 16
    e_bge   prog_start_ehv
    lbzx    r6, r25, r31
    e_slwi  r6, r6, 24
    e_addi  r10, r31, 1
    lbzx    r11, r25, r10
    e_slwi  r11, r11, 16
    or      r6, r6, r11
    e_addi  r10, r31, 2
    lbzx    r11, r25, r10
    e_slwi  r11, r11, 8
    or      r6, r6, r11
    e_addi  r10, r31, 3
    lbzx    r11, r25, r10
    or      r6, r6, r11
    stwx    r6, r24, r31
    e_addi  r31, r31, 4
    e_cmp16i r31, 8
    e_bne   prog_word_next
    se_isync
    msync
prog_word_next:
    e_b     prog_word_loop

prog_start_ehv:
    se_isync
    msync
    /* MCR[EHV] = 1 (0x01) on BOTH controllers */
    e_lwz   r5, FLASH_MCR(r27)
    e_ori   r5, r5, 0x01
    e_stw   r5, FLASH_MCR(r27)
    e_lwz   r5, FLASH_MCR(r28)
    e_ori   r5, r5, 0x01
    e_stw   r5, FLASH_MCR(r28)
    msync

    mfspr   r5, 284
    e_stw   r5, 12(r1)              /* page start TBL */

prog_wait_done:
    e_bl    clear_wdg
    e_lwz   r5, FLASH_MCR(r27)
    e_andi. r6, r5, 0x0400          /* A DONE */
    e_beq   prog_wait_chk_time
    e_lwz   r7, FLASH_MCR(r28)
    e_andi. r6, r7, 0x0400          /* B DONE */
    e_bne   prog_page_done

prog_wait_chk_time:
    mfspr   r6, 284
    e_lwz   r8, 12(r1)
    subf    r8, r8, r6
    e_lis   r9, 0x9896
    e_or2i  r9, 0x8000              /* ~10 s timeout */
    cmplw   r8, r9
    e_bgt   prog_page_timeout

    e_lwz   r8, 8(r1)
    subf    r8, r8, r6
    e_lis   r9, 0x0300              /* ~200 ms responsePending */
    cmplw   r8, r9
    e_blt   prog_wait_done

    e_stw   r6, 8(r1)
    e_li    r3, 0x36
    e_bl    send_response_pending
    e_b     prog_wait_done

prog_page_timeout:
    e_li    r31, 0
    e_b     prog_clr_ehv
prog_page_done:
    e_andi. r5, r5, 0x0200          /* A PEG */
    e_andi. r7, r7, 0x0200          /* B PEG */
    and     r31, r5, r7
prog_clr_ehv:
    e_li    r6, 0x01
    e_lwz   r5, FLASH_MCR(r27)
    andc    r5, r5, r6
    e_stw   r5, FLASH_MCR(r27)
    e_lwz   r5, FLASH_MCR(r28)
    andc    r5, r5, r6
    e_stw   r5, FLASH_MCR(r28)
    msync

    e_cmp16i r31, 0
    e_beq   prog_fail

    e_addi  r24, r24, 16
    e_addi  r25, r25, 16
    e_add16i r26, r26, -16
    e_b     prog_page_loop

prog_ok:
    e_li    r31, 0
    e_b     prog_cleanup
prog_fail:
    e_li    r31, 1

prog_cleanup:
    /* Clear PGM (0x10) on BOTH controllers */
    e_li    r6, 0x10
    e_lwz   r5, FLASH_MCR(r27)
    andc    r5, r5, r6
    e_stw   r5, FLASH_MCR(r27)
    e_lwz   r5, FLASH_MCR(r28)
    andc    r5, r5, r6
    e_stw   r5, FLASH_MCR(r28)
    msync

    e_bl    flash_relock_all

    /* Restore FLASH_BIUCR[0] on both controllers */
    e_li    r6, 0x01
    e_lwz   r5, FLASH_BIUCR(r27)
    andc    r5, r5, r6
    or      r5, r5, r29
    e_stw   r5, FLASH_BIUCR(r27)

    e_lwz   r5, FLASH_BIUCR(r28)
    andc    r5, r5, r6
    or      r5, r5, r30
    e_stw   r5, FLASH_BIUCR(r28)
    msync

    e_bl    cache_flush_inv
    e_li    r3, 0
    e_bl    tlb_flash_set_write
    se_mr   r3, r31
    e_b     prog_ret

prog_bad_args:
    e_li    r3, 2

prog_ret:
    e_lwz   r24, 16(r1)
    e_lwz   r25, 20(r1)
    e_lwz   r26, 24(r1)
    e_lwz   r27, 28(r1)
    e_lwz   r28, 32(r1)
    e_lwz   r29, 36(r1)
    e_lwz   r30, 40(r1)
    e_lwz   r31, 44(r1)
    e_lwz   r0, 68(r1)
    se_mtlr r0
    e_addi  r1, r1, 64
    se_blr
