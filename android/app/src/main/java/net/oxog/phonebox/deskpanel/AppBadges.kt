package net.oxog.phonebox.deskpanel

import android.app.Notification
import android.os.Build
import android.os.Process
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification

/**
 * How many notifications each app has in the phone's shade, for the badges of the Apps (this device) widget (#1541).
 * Off until the owner turns on its switch ([BridgePrefs.badgesEnabled]); [PhoneNotificationListener] feeds it. Only an app's
 * package name and a number are kept, in memory: never a title, a text or a sender, nothing is stored, logged or sent to the
 * computer. A notification that is read or cleared leaves the shade, and its count goes with it.
 */
object AppBadges {
    private val counts = BadgeCounts()

    /** Tells the panel on screen that a count changed; null while it is paused. */
    @Volatile var onChange: (() -> Unit)? = null

    fun current(): Map<String, Int> = counts.perApp()

    /** Counts what is in the shade now: the listener connected, or the switch was turned on while it was connected. */
    fun seed(listener: NotificationListenerService) {
        val ranking = try { listener.currentRanking } catch (_: Exception) { null }
        val active = try { listener.activeNotifications } catch (_: Exception) { null }
        tell(counts.replace(active.orEmpty().map { Triple(keyOf(it), it.packageName, count(it, ranking)) }))
    }

    fun posted(sbn: StatusBarNotification, ranking: NotificationListenerService.RankingMap?) =
        tell(counts.set(keyOf(sbn), sbn.packageName, count(sbn, ranking)))

    fun removed(sbn: StatusBarNotification) = tell(counts.remove(keyOf(sbn)))

    fun clear() = tell(counts.replace(emptyList()))

    private fun tell(changed: Boolean) { if (changed) onChange?.invoke() }

    private fun keyOf(sbn: StatusBarNotification) = sbn.key ?: "${sbn.packageName}|${sbn.id}|${sbn.tag}"

    private fun count(sbn: StatusBarNotification, ranking: NotificationListenerService.RankingMap?): Int {
        val n = sbn.notification ?: return 0
        // the widget lists this user's apps: a work profile's or a cloned app's notification is not this app's
        return BadgeCounts.of(n.flags, n.number, sbn.user == Process.myUserHandle(), badgeAllowed(sbn.key, ranking))
    }

    /** Android's own "app icon badges" setting of the app and the channel (Android 8 and later). */
    private fun badgeAllowed(key: String?, ranking: NotificationListenerService.RankingMap?): Boolean {
        if (Build.VERSION.SDK_INT < 26 || key == null || ranking == null) return true
        val r = NotificationListenerService.Ranking()
        return !ranking.getRanking(key, r) || r.canShowBadge()
    }
}

/** The counting of [AppBadges], kept apart from Android's services so the unit tests can check it. */
class BadgeCounts {
    private class Held(val pkg: String, val count: Int)
    private val held = HashMap<String, Held>()

    /** Each of these says whether an app's count changed. A [count] of 0 is a notification that gets no badge. */
    @Synchronized
    fun set(key: String, pkg: String, count: Int): Boolean = changes {
        if (count > 0) held[key] = Held(pkg, count) else held.remove(key)
    }

    @Synchronized
    fun remove(key: String): Boolean = changes { held.remove(key) }

    @Synchronized
    fun replace(all: List<Triple<String, String, Int>>): Boolean = changes {
        held.clear()
        for ((key, pkg, count) in all) if (count > 0) held[key] = Held(pkg, count)
    }

    @Synchronized
    fun perApp(): Map<String, Int> = held.values.groupBy { it.pkg }.mapValues { (_, list) -> list.sumOf { it.count }.coerceAtMost(MAX) }

    private inline fun changes(change: () -> Unit): Boolean {
        val before = perApp()
        change()
        return perApp() != before
    }

    companion object {
        private const val MAX = 999
        // a running call, download or service is not something to read, and its badge could not be cleared
        private const val STAYS = Notification.FLAG_ONGOING_EVENT or Notification.FLAG_NO_CLEAR or Notification.FLAG_FOREGROUND_SERVICE

        /** What one notification adds: the number its app gives it (a chat's unread messages), else 1; 0 for one without a badge. */
        fun of(flags: Int, number: Int, ownUser: Boolean, allowed: Boolean): Int =
            if (!ownUser || !allowed || flags and (STAYS or Notification.FLAG_GROUP_SUMMARY) != 0) 0 else number.coerceIn(1, MAX)
    }
}
