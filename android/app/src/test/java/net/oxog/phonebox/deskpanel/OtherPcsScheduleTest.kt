package net.oxog.phonebox.deskpanel

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Test

class OtherPcsScheduleTest {
    @Test
    fun theOtherComputersAreAskedOneAtATimeInTurn() {
        val s = OtherPcsSchedule()
        val ids = listOf("a", "b", "c")
        assertEquals(listOf("a", "b", "c", "a"), (0 until 4).map { s.pick(ids, 0) })
        assertNull(s.pick(emptyList(), 0))
    }

    @Test
    fun aComputerThatCantBeReachedBacksOffLongerEachTimeUpToFiveMinutes() {
        assertEquals(listOf(30_000L, 60_000L, 120_000L, 240_000L, 300_000L, 300_000L), (1..6).map { OtherPcsSchedule.backOffMs(it) })
        val s = OtherPcsSchedule()
        val ids = listOf("a", "b")
        assertEquals("a", s.pick(ids, 0))
        s.missed("a", 0)
        assertEquals("b", s.pick(ids, 15_000))
        assertEquals("b", s.pick(ids, 29_999)) // a still waits
        assertEquals("a", s.pick(ids, 30_000))
        s.missed("a", 30_000)
        s.missed("b", 30_000)
        assertNull(s.pick(ids, 59_999)) // nobody to ask: no request at all
        assertEquals("b", s.pick(ids, 60_000))
        s.answered("a")
        assertEquals("a", s.pick(ids, 60_001)) // an answer ends the back-off
    }

    @Test
    fun theAnswerReachesThePanelWithTheBannersFieldsOnly() {
        val body = """{"count":2,"items":[
            {"id":"a1","source":"Claude Code","project":"app","tool":"Run a command","kind":"permission","machine":null,"expiresAt":123,"detail":"rm -rf /"},
            {"id":"","tool":"no id"}],"extra":"x"}"""
        val json = OtherPcsSchedule.forPanel("pin", "Ubuntu\u0007 PC", body)!!
        assertEquals("pin", json.getString("pc"))
        assertEquals("Ubuntu PC", json.getString("name"))
        assertEquals(2, json.getInt("count"))
        val items = json.getJSONArray("items")
        assertEquals(1, items.length())
        val a = items.getJSONObject(0)
        assertEquals(setOf("id", "source", "project", "tool", "kind", "machine", "expiresAt"), a.keys().asSequence().toSet())
        assertEquals("", a.getString("machine"))
        assertEquals(123L, a.getLong("expiresAt"))
        assertFalse(json.toString().contains("rm -rf"))
        assertNull(OtherPcsSchedule.forPanel("pin", "x", "<html>"))
    }
}
