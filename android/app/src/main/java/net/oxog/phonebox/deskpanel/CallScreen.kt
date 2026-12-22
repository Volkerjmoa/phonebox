package net.oxog.phonebox.deskpanel

import android.app.ActivityOptions
import android.app.Notification
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification

/**
 * Opens an app's call screen when it rings while the panel is in front (#2112). Android launches a call's full-screen intent
 * by itself only while the screen is off or locked; a desk panel's screen is always on, so an internet call (Telegram, a VoIP
 * app) would otherwise stay a heads-up notification. Off by default (Settings › Kiosk). Reads only the category, the call type,
 * the channel importance and the intents: never the text, and nothing is sent to the computer.
 */
object CallScreen {
    private val main by lazy { Handler(Looper.getMainLooper()) }
    private val keys = CallScreenKeys()

    /** Called for every posted notification; does nothing unless the switch is on and the panel is in front. */
    fun posted(context: Context, sbn: StatusBarNotification, ranking: NotificationListenerService.RankingMap?, dialer: () -> String?) {
        if (!BridgePrefs.callScreenEnabled(context) || !MainActivity.panelInFront) return
        val n = sbn.notification ?: return
        if (n.category != Notification.CATEGORY_CALL) return // cheap first: almost every notification stops here
        val pick = pick(
            pkg = sbn.packageName, own = context.packageName, dialer = dialer(), category = n.category,
            callType = n.extras?.getInt("android.callType", 0) ?: 0,
            hasFullScreen = n.fullScreenIntent != null, hasContent = n.contentIntent != null,
            importanceHigh = importanceHigh(sbn, n, ranking),
        )
        val intent = when (pick) { Pick.FULL_SCREEN -> n.fullScreenIntent; Pick.CONTENT -> n.contentIntent; Pick.NONE -> null } ?: return
        if (!keys.firstTime(keyOf(sbn))) return // apps update the notification while it rings; a call closed by the user stays closed
        main.post { if (MainActivity.panelInFront) send(intent) }
    }

    /** The call notification went away: the next call under the same key is a new call. */
    fun removed(sbn: StatusBarNotification) = keys.forget(keyOf(sbn))

    fun clear() = keys.clear()

    enum class Pick { NONE, FULL_SCREEN, CONTENT }

    /**
     * Which intent opens the call screen: the full-screen intent of a ringing CATEGORY_CALL notification, or its content intent
     * when it has none and is on a high-importance channel. Never this app's own, the default dialer's or the in-call UI's (it
     * opens its screen itself), and never a call already in progress (CallStyle's ongoing type).
     */
    fun pick(pkg: String, own: String, dialer: String?, category: String?, callType: Int,
             hasFullScreen: Boolean, hasContent: Boolean, importanceHigh: Boolean): Pick {
        if (category != Notification.CATEGORY_CALL) return Pick.NONE
        if (pkg == own || pkg == dialer || pkg in NotificationFilter.IN_CALL_UIS) return Pick.NONE
        if (callType == CALL_TYPE_ONGOING) return Pick.NONE
        if (!importanceHigh) return Pick.NONE
        return when { hasFullScreen -> Pick.FULL_SCREEN; hasContent -> Pick.CONTENT; else -> Pick.NONE }
    }

    /** Notification.CallStyle's type for a call in progress (1 is incoming, 3 screening). */
    const val CALL_TYPE_ONGOING = 2

    private fun keyOf(sbn: StatusBarNotification) = sbn.key ?: "${sbn.packageName}|${sbn.id}|${sbn.tag}"

    @Suppress("DEPRECATION")
    private fun importanceHigh(sbn: StatusBarNotification, n: Notification, map: NotificationListenerService.RankingMap?): Boolean {
        if (Build.VERSION.SDK_INT < 26) return n.priority >= Notification.PRIORITY_HIGH
        val ranking = NotificationListenerService.Ranking()
        return try { map?.getRanking(sbn.key, ranking) == true && ranking.importance >= NotificationManager.IMPORTANCE_HIGH }
        catch (_: Exception) { false }
    }

    private fun send(intent: PendingIntent) {
        try {
            if (Build.VERSION.SDK_INT >= 34) {
                // from Android 14 the sender has to say it lends its foreground state (the panel in front) to the app's activity
                val options = ActivityOptions.makeBasic()
                    .setPendingIntentBackgroundActivityStartMode(ActivityOptions.MODE_BACKGROUND_ACTIVITY_START_ALLOWED).toBundle()
                intent.send(null, 0, null, null, null, null, options)
            } else intent.send()
        } catch (_: Exception) {} // the call ended (cancelled intent) or the app refused: the heads-up stays as before
    }
}

/** The calls already opened, by notification key: each is opened once until its notification goes away. */
class CallScreenKeys {
    private val opened = HashSet<String>()

    @Synchronized fun firstTime(key: String): Boolean = opened.add(key)
    @Synchronized fun forget(key: String) { opened.remove(key) }
    @Synchronized fun clear() = opened.clear()
}
