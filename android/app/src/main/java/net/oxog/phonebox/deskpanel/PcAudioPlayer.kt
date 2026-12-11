package net.oxog.phonebox.deskpanel

import android.media.AudioAttributes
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
class PcAudioPlayer(private val link: AgentLink) {
    private val gate = Any()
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

    private fun loop(gen: Int) {
        try { Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO) } catch (_: Exception) {}
        val alive = { active && gen == generation }
        var retryMs = 500L
        while (alive()) {
            var track: AudioTrack? = null
            var body: Closeable? = null
            try {
                // readTimeout = 0: the stream stays open across silent pauses until the user switches back to computer.
                val reached = link.stream("/api/media/audio-stream", 0)
                    ?: throw java.io.IOException("offline")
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
                val attached = synchronized(gate) {
                    if (!alive()) false
                    else { currentStream = body; true }
                }
                if (!attached) {
                    try { body.close() } catch (_: Exception) {}
                    return
                }
                retryMs = 500L
                track = buildTrack()
                track.play()
                val buf = ByteArray(CHUNK_BYTES)
                while (alive()) {
                    val n = reply.body.read(buf)
                    if (n < 0) break
                    if (n == 0) continue
                    var off = 0
                    while (off < n && alive()) {
                        val written = track.write(buf, off, n - off)
                        if (written <= 0) break
                        off += written
                    }
                }
            } catch (_: Exception) {
                if (!alive()) break
                try { Thread.sleep(retryMs) } catch (_: InterruptedException) { break }
                retryMs = minOf(retryMs * 2, 4_000L)
            } finally {
                synchronized(gate) { if (currentStream === body) currentStream = null }
                try { body?.close() } catch (_: Exception) {}
                try { track?.pause() } catch (_: Exception) {}
                try { track?.flush() } catch (_: Exception) {}
                try { track?.release() } catch (_: Exception) {}
            }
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
    }
}
