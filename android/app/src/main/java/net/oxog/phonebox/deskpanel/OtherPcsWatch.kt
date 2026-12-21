package net.oxog.phonebox.deskpanel

import org.json.JSONArray
import org.json.JSONObject
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit

/**
 * Which of the other paired computers to ask next for its waiting cards, and when (#2169): one computer per tick, in
 * turn, and a computer that can't be reached waits longer each time (30 s, 1, 2, 4, then 5 minutes) before it is asked
 * again, so a computer that is off costs nothing more than a try every few minutes.
 */
internal class OtherPcsSchedule {
    private val misses = HashMap<String, Int>()
    private val notBefore = HashMap<String, Long>()
    private var last: String? = null

    /** The computer to ask now: the one after the last asked, among [ids] in their stored order, that is not waiting
     *  out a back-off. Null when there is none. */
    @Synchronized
    fun pick(ids: List<String>, nowMs: Long): String? {
        misses.keys.retainAll(ids.toSet())
        notBefore.keys.retainAll(ids.toSet())
        if (ids.isEmpty()) return null
        val start = ids.indexOf(last) + 1
        for (i in ids.indices) {
            val id = ids[(start + i) % ids.size]
            if ((notBefore[id] ?: 0L) <= nowMs) { last = id; return id }
        }
        return null
    }

    @Synchronized
    fun answered(id: String) { misses.remove(id); notBefore.remove(id) }

    @Synchronized
    fun missed(id: String, nowMs: Long) {
        val n = (misses[id] ?: 0) + 1
        misses[id] = n
        notBefore[id] = nowMs + backOffMs(n)
    }

    companion object {
        const val INTERVAL_MS = 15_000L
        private const val LONGEST_MS = 5 * 60_000L

        fun backOffMs(misses: Int): Long = minOf(2 * INTERVAL_MS shl (misses - 1).coerceIn(0, 4), LONGEST_MS)

        private const val MAX_ITEMS = 50
        private const val MAX_TEXT = 120

        /**
         * The agent's answer, checked and cut down for the panel: the computer's id and the name stored on this phone,
         * and per card only id, source, project, tool, kind, machine and expiresAt, each text short and plain. Null
         * when it is not such an answer (an older agent without the path says 404, which never gets here).
         */
        fun forPanel(pcId: String, pcName: String, body: String): JSONObject? = try {
            val root = JSONObject(body)
            val items = root.getJSONArray("items")
            val out = JSONArray()
            for (i in 0 until minOf(items.length(), MAX_ITEMS)) {
                val a = items.getJSONObject(i)
                fun text(name: String) = a.optString(name, "").takeIf { !a.isNull(name) }.orEmpty()
                    .filter { !it.isISOControl() }.take(MAX_TEXT)
                val id = text("id")
                if (id.isEmpty()) continue
                out.put(JSONObject().put("id", id).put("source", text("source")).put("project", text("project"))
                    .put("tool", text("tool")).put("kind", text("kind")).put("machine", text("machine"))
                    .put("expiresAt", a.optLong("expiresAt", 0L)))
            }
            JSONObject().put("pc", pcId).put("name", pcName.filter { !it.isISOControl() }.take(MAX_TEXT))
                .put("count", minOf(root.optInt("count", out.length()).coerceAtLeast(0), 999)).put("items", out)
        } catch (_: Exception) { null }
    }
}

/**
 * Asks the other paired computers, one per tick and at most every 15 s, how many cards wait there, while the panel
 * asks for it ([want]: the Display switch is on and the night screen is off) and is on screen ([onScreen]: resumed and
 * not released by standby). Each answer goes to the panel through [deliver]; a computer that stops answering is cleared
 * there. Only the count and the banner's fields are asked for, never a card's text, and nothing is answered from here.
 */
internal class OtherPcsWatch(
    private val link: AgentLink,
    private val onScreen: () -> Boolean,
    private val deliver: (JSONObject) -> Unit,
) {
    private val schedule = OtherPcsSchedule()
    private val worker = Executors.newSingleThreadScheduledExecutor()
    private var task: ScheduledFuture<*>? = null
    @Volatile private var wanted = false

    /** The panel's half: on while its switch is on and the night screen is off. */
    @Synchronized
    fun want(on: Boolean) {
        wanted = on
        update()
    }

    /** The activity's half, called on resume, pause and standby changes. */
    @Synchronized
    fun update() {
        val run = wanted && onScreen()
        if (run && task == null) {
            task = try {
                worker.scheduleWithFixedDelay({ tick() }, 0, OtherPcsSchedule.INTERVAL_MS, TimeUnit.MILLISECONDS)
            } catch (_: java.util.concurrent.RejectedExecutionException) { null }
        } else if (!run) {
            task?.cancel(false)
            task = null
        }
    }

    fun close() {
        synchronized(this) { task?.cancel(false); task = null }
        worker.shutdownNow()
    }

    private fun tick() {
        try {
            if (!wanted || !onScreen()) return
            val others = link.otherPcs()
            val id = schedule.pick(others.map { it.id }, System.currentTimeMillis()) ?: return
            val pc = others.first { it.id == id }
            val reply = link.waitingOn(pc)
            val json = reply?.let { r ->
                try { if (r.code == 200) r.body.bufferedReader(Charsets.UTF_8).use { it.readText().take(64 * 1024) } else null }
                finally { runCatching { r.body.close() } }
            }?.let { OtherPcsSchedule.forPanel(pc.id, pc.name, it) }
            if (json == null) {
                schedule.missed(id, System.currentTimeMillis())
                // what the panel showed for it may be gone by now: it is cleared until the computer answers again
                deliver(JSONObject().put("pc", pc.id).put("name", pc.name).put("count", 0).put("items", JSONArray()))
            } else {
                schedule.answered(id)
                deliver(json)
            }
        } catch (_: Exception) {
            // the next tick tries again
        }
    }
}
