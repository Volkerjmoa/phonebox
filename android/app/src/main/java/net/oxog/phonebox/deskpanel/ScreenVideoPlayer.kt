package net.oxog.phonebox.deskpanel

import android.media.MediaCodec
import android.media.MediaFormat
import android.os.Build
import android.view.Surface
import java.io.DataInputStream
import java.io.InputStream
import java.nio.ByteBuffer
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong
import kotlin.math.roundToInt

/** A surface takes one decoder at a time: a player's turn comes once every player before it has let go of it. */
internal class SurfaceTurn(@Volatile private var before: SurfaceTurn?) {
    private val over = CountDownLatch(1)

    fun end() = over.countDown()

    /** False when one before still holds the surface: it then stays in the way of the players after this one too. */
    fun await(millis: Long): Boolean = freeBy(System.nanoTime() + millis * 1_000_000)

    private fun freeBy(until: Long): Boolean {
        val b = before ?: return true
        if (!b.over.await(until - System.nanoTime(), TimeUnit.NANOSECONDS) || !b.freeBy(until)) return false
        before = null
        return true
    }
}

/**
 * The computer's screen from the agent's /api/camera/video (H.264 in fragmented MP4, one frame a fragment) decoded
 * straight onto a surface, each frame shown as soon as it is out: the WebView's own player kept every frame waiting
 * for a few hundred milliseconds.
 */
internal class ScreenVideoPlayer(
    private val open: () -> InputStream?,
    private val surface: Surface,
    private val onLive: (width: Int, height: Int) -> Unit,
    private val onEnd: (wasLive: Boolean) -> Unit,
    private val onStats: (Stats) -> Unit = {},
    before: ScreenVideoPlayer? = null,
) {
    /**
     * One second of the stream: frames shown and skipped, data received, how long the decoder took per frame, and how
     * much later than the stream's best the frames arrived (the link falling behind the picture).
     */
    class Stats(val fps: Int, val skipped: Int, val kbps: Int, val decodeMs: Int, val lagMs: Int)

    private val bytes = AtomicLong()
    private val lagSum = AtomicLong()
    private val lagCount = AtomicInteger()
    @Volatile private var stopped = false
    @Volatile private var input: InputStream? = null
    @Volatile private var live = false
    private val thread = Thread({ run() }, "screen-video")
    private val turn: SurfaceTurn = SurfaceTurn(before?.turn)

    fun start() = thread.start()

    /**
     * Never blocks the caller (the main thread): closing a TLS stream can wait on the network, so it is closed on a thread
     * of its own, and the decoder ends by itself. A surface that goes away before that only makes the decoder fail, which
     * ends it the same way.
     */
    fun stop() {
        stopped = true
        thread.interrupt()
        Thread({ try { input?.close() } catch (_: Exception) {} }, "screen-video-stop").start()
    }

    private fun run() {
        var codec: MediaCodec? = null
        var drain: Thread? = null
        try {
            val stream = DataInputStream(open()?.also { input = it } ?: return)
            if (stopped) return
            var size = 0 to 0
            var lengthSize = 4
            var timescale = 0L
            var best = Long.MAX_VALUE
            while (!stopped) {
                var length = stream.readInt().toLong() and 0xffffffffL
                val type = stream.readInt()
                var header = 8L
                if (length == 1L) { length = stream.readLong(); header = 16L }
                val bodyLength = length - header
                if (bodyLength < 0 || bodyLength > MAX_BOX) return
                val body = ByteArray(bodyLength.toInt())
                stream.readFully(body)
                when (type) {
                    MOOV -> {
                        if (codec != null) return // a second stream header: not this player's stream any more
                        val avc = Avc.read(body) ?: return
                        size = avc.width to avc.height
                        lengthSize = avc.lengthSize
                        timescale = avc.timescale
                        if (!turn.await(2_000) || stopped) return
                        codec = decoder(avc)
                        val c = codec
                        drain = Thread({ drain(c, size) }, "screen-video-out").also { it.start() }
                    }
                    MOOF -> if (timescale > 0) decodeTime(body)?.let { t ->
                        // arrival against the frame's own time: the smallest gap is the link at its best, the rest is lag
                        val gap = System.nanoTime() / 1_000_000 - t * 1000 / timescale
                        if (gap < best) best = gap
                        lagSum.addAndGet(gap - best)
                        lagCount.incrementAndGet()
                    }
                    MDAT -> codec?.let { bytes.addAndGet(body.size.toLong()); feed(it, body, lengthSize) }
                }
            }
        } catch (_: Exception) {
            // the stream closed, the agent stopped it, or this phone's decoder gave up: the panel falls back
        } finally {
            stopped = true
            drain?.interrupt()
            try { drain?.join(1000) } catch (_: InterruptedException) {}
            codec?.let { c -> try { c.stop() } catch (_: Exception) {}; try { c.release() } catch (_: Exception) {} }
            turn.end()
            try { input?.close() } catch (_: Exception) {}
            onEnd(live)
        }
    }

    private fun decoder(avc: Avc): MediaCodec {
        val codec = MediaCodec.createDecoderByType(MIME)
        fun format(tuned: Boolean) = MediaFormat.createVideoFormat(MIME, avc.width, avc.height).apply {
            setByteBuffer("csd-0", ByteBuffer.wrap(START + avc.sps))
            setByteBuffer("csd-1", ByteBuffer.wrap(START + avc.pps))
            if (!tuned) return@apply
            if (Build.VERSION.SDK_INT >= 30) setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
            if (Build.VERSION.SDK_INT >= 23) setInteger(MediaFormat.KEY_PRIORITY, 0)
            // Qualcomm decoders hold frames for reordering unless told the stream has none (it has no B-frames)
            if (codec.name.startsWith("OMX.qcom") || codec.name.startsWith("c2.qti")) {
                setInteger("vendor.qti-ext-dec-picture-order.enable", 1)
                setInteger("vendor.qti-ext-dec-low-latency.enable", 1)
            }
        }
        try {
            try { codec.configure(format(true), surface, null, 0) }
            catch (_: Exception) { codec.reset(); codec.configure(format(false), surface, null, 0) }
            codec.setVideoScalingMode(MediaCodec.VIDEO_SCALING_MODE_SCALE_TO_FIT)
            codec.start()
        } catch (e: Exception) {
            codec.release() // nobody else has it yet
            throw e
        }
        return codec
    }

    // length-prefixed NAL units (MP4) to start codes (what the decoder reads), all of one frame in one buffer
    private fun feed(codec: MediaCodec, mdat: ByteArray, lengthSize: Int) {
        val out = java.io.ByteArrayOutputStream(mdat.size + 16)
        var pos = 0
        while (pos + lengthSize <= mdat.size) {
            var n = 0
            for (i in 0 until lengthSize) n = (n shl 8) or (mdat[pos + i].toInt() and 0xff)
            pos += lengthSize
            if (n <= 0 || pos + n > mdat.size) break
            out.write(START)
            out.write(mdat, pos, n)
            pos += n
        }
        val frame = out.toByteArray()
        while (!stopped) {
            val index = codec.dequeueInputBuffer(20_000)
            if (index < 0) continue
            val buffer = codec.getInputBuffer(index) ?: return
            buffer.clear()
            buffer.put(frame)
            codec.queueInputBuffer(index, 0, frame.size, System.nanoTime() / 1000, 0)
            return
        }
    }

    private fun drain(codec: MediaCodec, size: Pair<Int, Int>) {
        val info = MediaCodec.BufferInfo()
        var shown = 0
        var skipped = 0
        var decodeUs = 0L
        var since = System.nanoTime()
        try {
            while (!stopped) {
                val now = System.nanoTime()
                if (now - since >= 1_000_000_000L) {
                    val seconds = (now - since) / 1e9
                    val arrived = lagCount.getAndSet(0)
                    val lag = lagSum.getAndSet(0)
                    onStats(Stats((shown / seconds).roundToInt(), skipped, (bytes.getAndSet(0) * 8 / 1000 / seconds).roundToInt(),
                        if (shown > 0) (decodeUs / shown / 1000).toInt() else 0, if (arrived > 0) (lag / arrived).toInt() else 0))
                    shown = 0; skipped = 0; decodeUs = 0; since = now
                }
                var index = codec.dequeueOutputBuffer(info, 20_000)
                if (index < 0) continue
                // several frames out at once: only the newest is worth showing
                while (true) {
                    val next = codec.dequeueOutputBuffer(info, 0)
                    if (next < 0) break
                    codec.releaseOutputBuffer(index, false)
                    skipped++
                    index = next
                }
                codec.releaseOutputBuffer(index, true)
                shown++
                decodeUs += (System.nanoTime() / 1000 - info.presentationTimeUs).coerceAtLeast(0) // fed with the time it went in
                if (!live) { live = true; onLive(size.first, size.second) }
            }
        } catch (_: Exception) {
            stopped = true
            try { input?.close() } catch (_: Exception) {}
        }
    }

    // 'tfdt': the fragment's decode time, in the track's timescale
    private fun decodeTime(moof: ByteArray): Long? {
        val at = Avc.find(moof, "tfdt") ?: return null
        if (at + 16 > moof.size) return null
        return if (moof[at + 4].toInt() == 1) Avc.u64(moof, at + 8) else Avc.u32(moof, at + 8)
    }

    private class Avc(val width: Int, val height: Int, val lengthSize: Int, val sps: ByteArray, val pps: ByteArray, val timescale: Long) {
        companion object {
            // 'avc1' holds the picture size, 'avcC' the SPS and PPS, 'mdhd' the timescale
            fun read(moov: ByteArray): Avc? {
                val media = find(moov, "mdhd") ?: return null
                val timescale = if (moov[media + 4].toInt() == 1) u32(moov, media + 24) else u32(moov, media + 16)
                val entry = find(moov, "avc1") ?: return null
                val config = find(moov, "avcC") ?: return null
                val width = u16(moov, entry + 4 + 24)
                val height = u16(moov, entry + 4 + 26)
                var p = config + 4
                if (p + 6 > moov.size) return null
                val lengthSize = (moov[p + 4].toInt() and 3) + 1
                val spsCount = moov[p + 5].toInt() and 31
                p += 6
                if (spsCount < 1) return null
                val spsLength = u16(moov, p)
                val sps = moov.copyOfRange(p + 2, p + 2 + spsLength)
                p += 2 + spsLength
                for (i in 1 until spsCount) p += 2 + u16(moov, p)
                if ((moov[p].toInt() and 0xff) < 1) return null
                val ppsLength = u16(moov, p + 1)
                val pps = moov.copyOfRange(p + 3, p + 3 + ppsLength)
                return if (width > 0 && height > 0) Avc(width, height, lengthSize, sps, pps, timescale) else null
            }

            fun u16(b: ByteArray, at: Int) = ((b[at].toInt() and 0xff) shl 8) or (b[at + 1].toInt() and 0xff)
            fun u32(b: ByteArray, at: Int) = (u16(b, at).toLong() shl 16) or u16(b, at + 2).toLong()
            fun u64(b: ByteArray, at: Int) = (u32(b, at) shl 32) or u32(b, at + 4)

            fun find(b: ByteArray, name: String): Int? {
                val n = name.toByteArray()
                for (i in 0..b.size - 4) if (b[i] == n[0] && b[i + 1] == n[1] && b[i + 2] == n[2] && b[i + 3] == n[3]) return i
                return null
            }
        }
    }

    private companion object {
        const val MIME = "video/avc"
        const val MOOV = 0x6d6f6f76 // "moov"
        const val MDAT = 0x6d646174 // "mdat"
        const val MOOF = 0x6d6f6f66 // "moof"
        const val MAX_BOX = 16L shl 20
        val START = byteArrayOf(0, 0, 0, 1)
    }
}
