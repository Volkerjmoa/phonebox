package net.oxog.phonebox.deskpanel

import android.app.Notification
import net.oxog.phonebox.deskpanel.CallScreen.Pick
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class CallScreenTest {
    private fun pick(pkg: String = "org.telegram.messenger", dialer: String? = "com.samsung.android.dialer",
                     category: String? = Notification.CATEGORY_CALL, callType: Int = 0, fullScreen: Boolean = true,
                     content: Boolean = true, high: Boolean = true) =
        CallScreen.pick(pkg, "net.oxog.phonebox.deskpanel", dialer, category, callType, fullScreen, content, high)

    @Test
    fun aRingingCallOpensItsFullScreenIntentOrElseItsContentIntent() {
        assertEquals(Pick.FULL_SCREEN, pick())
        assertEquals(Pick.FULL_SCREEN, pick(callType = 1))
        assertEquals(Pick.CONTENT, pick(fullScreen = false))
        assertEquals(Pick.NONE, pick(fullScreen = false, content = false))
    }

    @Test
    fun onlyCallsOnAHighImportanceChannel() {
        assertEquals(Pick.NONE, pick(category = Notification.CATEGORY_MESSAGE))
        assertEquals(Pick.NONE, pick(category = null))
        assertEquals(Pick.NONE, pick(category = "missed_call"))
        assertEquals(Pick.NONE, pick(high = false))
        assertEquals(Pick.NONE, pick(fullScreen = false, high = false))
    }

    @Test
    fun theDialerTheInCallUiThisAppAndACallInProgressAreLeftAlone() {
        assertEquals(Pick.NONE, pick(pkg = "com.samsung.android.dialer"))
        assertEquals(Pick.NONE, pick(pkg = "com.samsung.android.incallui"))
        assertEquals(Pick.NONE, pick(pkg = "net.oxog.phonebox.deskpanel"))
        assertEquals(Pick.NONE, pick(callType = CallScreen.CALL_TYPE_ONGOING))
        assertEquals(Pick.FULL_SCREEN, pick(dialer = null))
    }

    @Test
    fun aCallOpensOncePerKeyUntilItsNotificationGoes() {
        val keys = CallScreenKeys()
        assertTrue(keys.firstTime("0|org.telegram.messenger|1|null|10123"))
        assertFalse(keys.firstTime("0|org.telegram.messenger|1|null|10123")) // an update while it rings, or the user closed it
        assertTrue(keys.firstTime("0|com.atok|7|call|10200"))
        keys.forget("0|org.telegram.messenger|1|null|10123")
        assertTrue(keys.firstTime("0|org.telegram.messenger|1|null|10123")) // the next call
        keys.clear()
        assertTrue(keys.firstTime("0|com.atok|7|call|10200"))
    }
}
