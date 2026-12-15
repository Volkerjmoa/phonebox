package net.oxog.phonebox.deskpanel

import android.content.Context
import android.media.AudioAttributes
import android.media.AudioFocusRequest
import android.media.AudioFormat
import android.media.AudioManager
import android.media.AudioTrack
import android.os.Build
import android.os.Process
import java.io.Closeable

/**
 * Plays raw 48 kHz 16-bit LE stereo PCM streamed from the computer's agent (/api/media/audio-stream) through Android's
 * media audio stream (USAGE_MEDIA), so the phone routes it directly to its connected Bluetooth speaker or headphones.
 */
class PcAudioPlayer(private val context: Context, private val link: AgentLink) {
    private val gate = Any()
    private val focusListener = AudioManager.OnAudioFocusChangeListener { /* keep routing until switched back to computer */ }
    private var focusRequest: Any? = null // AudioFocusRequest on API 26+
    @Volatile var active: Boolean = false
        private set
    @Volatile private var generation = 0
    @Volatile private var currentStream: Closeable? = null
    private var worker: Thread? = null

    fun start() {
        val thread: Thread
        synchronized(gate) {
            if (active) return
            active = true
            val gen = ++generation
            thread = Thread({ loop(gen) }, "phonebox-pc-audio").apply { isDaemon = true }
            worker = thread
        }
        thread.start()
    }

    fun stop() {
        val streamToClose: Closeable?
        val threadToInterrupt: Thread?
        synchronized(gate) {
            active = false
            ++generation
            streamToClose = currentStream
            currentStream = null
            threadToInterrupt = worker
            worker = null
        }
        try { streamToClose?.close() } catch (_: Exception) {}
        threadToInterrupt?.interrupt()
    }

    @Suppress("DEPRECATION")
    private fun requestFocus() {
        try {
            val am = context.getSystemService(Context.AUDIO_SERVICE) as? AudioManager ?: return
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                val attrs = AudioAttributes.Builder()
                    .setUsage(AudioAttributes.USAGE_MEDIA)
                    .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC)
                    .build()
                val req = AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN)
                    .setAudioAttributes(attrs)
                    .setOnAudioFocusChangeListener(focusListener)
                    .build()
                focusRequest = req
                am.requestAudioFocus(req)
            } else {
                am.requestAudioFocus(focusListener, AudioManager.STREAM_MUSIC, AudioManager.AUDIOFOCUS_GAIN)
            }
        } catch (_: Exception) {}
    }

    @Suppress("DEPRECATION")
    private fun abandonFocus() {
        try {
            val am = context.getSystemService(Context.AUDIO_SERVICE) as? AudioManager ?: return
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                (focusRequest as? AudioFocusRequest)?.let { am.abandonAudioFocusRequest(it) }
                focusRequest = null
            } else {
                am.abandonAudioFocus(focusListener)
            }
        } catch (_: Exception) {}
    }

    private fun loop(gen: Int) {
        try { Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO) } catch (_: Exception) {}
        val alive = { active && gen == generation }
        var retryMs = 500L
        if (alive()) requestFocus()
        try {
            while (alive()) {
                var track: AudioTrack? = null
                var body: Closeable? = null
                var activeConn: Closeable? = null
                var handle: Closeable? = null
                try {
                    // Bounded timeout: the agent sends a 4-byte silent keepalive every 4 s across pauses, so a stalled
                    // USB tunnel times out promptly and falls back to Wi-Fi, while stop() aborts via onConnect immediately.
                    val reached = link.stream("/api/media/audio-stream", READ_TIMEOUT_MS, onConnect = { conn ->
                        activeConn = conn
                        val keep = synchronized(gate) {
                            if (!alive()) false
                            else { currentStream = conn; true }
                        }
                        if (!keep) try { conn.close() } catch (_: Exception) {}
                    }) ?: throw java.io.IOException("offline")
                    val reply = reached.reply
                    if (reply.code != 200) {
                        reply.body.close()
                        if (reply.code == 403 || reply.code == 501 || reply.code == 404) {
                            // Agent disabled listening opt-in or does not support PC audio routing: stop retrying.
                            synchronized(gate) { if (gen == generation) active = false }
                            return
                        }
                        throw java.io.IOException("HTTP ${reply.code}")
                    }
                    body = reply.body
                    val closeBoth = Closeable {
                        try { body?.close() } catch (_: Exception) {}
                        try { activeConn?.close() } catch (_: Exception) {}
                    }
                    handle = closeBoth
                    val attached = synchronized(gate) {
                        if (!alive()) false
                        else { currentStream = closeBoth; true }
                    }
                    if (!attached) {
                        closeBoth.close()
                        return
                    }
                    retryMs = 500L
                    track = buildTrack()
                    track.play()
                    val buf = ByteArray(CHUNK_BYTES)
                    var carry = 0 // 0..3 leftover bytes from an incomplete 4-byte stereo 16-bit PCM frame
                    while (alive()) {
                        val n = reply.body.read(buf, carry, buf.size - carry)
                        if (n < 0) break
                        if (n == 0) continue
                        val total = carry + n
                        val aligned = total and 3.inv()
                        var off = 0
                        var writeFailed = false
                        while (off < aligned && alive()) {
                            val written = track.write(buf, off, aligned - off)
                            if (written <= 0) {
                                writeFailed = true
                                break
                            }
                            off += written
                        }
                        if (writeFailed) throw java.io.IOException("AudioTrack write failed")
                        carry = total - aligned
                        if (carry > 0 && aligned > 0) System.arraycopy(buf, aligned, buf, 0, carry)
                    }
                } catch (_: Exception) {
                    if (!alive()) break
                    try { Thread.sleep(retryMs) } catch (_: InterruptedException) { break }
                    retryMs = minOf(retryMs * 2, 4_000L)
                } finally {
                    synchronized(gate) {
                        if (currentStream === handle || currentStream === activeConn) currentStream = null
                    }
                    try { body?.close() } catch (_: Exception) {}
                    try { activeConn?.close() } catch (_: Exception) {}
                    try { track?.pause() } catch (_: Exception) {}
                    try { track?.flush() } catch (_: Exception) {}
                    try { track?.release() } catch (_: Exception) {}
                }
            }
        } finally {
            abandonFocus()
        }
    }

    @Suppress("DEPRECATION")
    private fun buildTrack(): AudioTrack {
        val minBuf = AudioTrack.getMinBufferSize(SAMPLE_RATE, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT)
        val bufBytes = maxOf(if (minBuf > 0) minBuf else CHUNK_BYTES * 4, CHUNK_BYTES * 4)
        val attrs = AudioAttributes.Builder()
            .setUsage(AudioAttributes.USAGE_MEDIA)
            .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC)
            .build()
        val format = AudioFormat.Builder()
            .setSampleRate(SAMPLE_RATE)
            .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
            .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO)
            .build()
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            AudioTrack.Builder()
                .setAudioAttributes(attrs)
                .setAudioFormat(format)
                .setBufferSizeInBytes(bufBytes)
                .setTransferMode(AudioTrack.MODE_STREAM)
                .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
                .build()
        } else {
            AudioTrack(attrs, format, bufBytes, AudioTrack.MODE_STREAM, AudioManager.AUDIO_SESSION_ID_GENERATE)
        }
    }

    companion object {
        private const val SAMPLE_RATE = 48_000
        private const val CHUNK_BYTES = 3840 // 20 ms of 48 kHz 16-bit stereo PCM
        private const val READ_TIMEOUT_MS = 10_000 // bounded for USB/Wi-Fi fallback; agent sends 4 s keepalives
    }
}
