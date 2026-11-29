package com.tvos.remote

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class ProtocolTest {
    @Test
    fun PressIsOneJsonMessage() {
        assertEquals("""{"v":1,"type":"press","key":"up"}""", Protocol.press(RemoteKey.Up))
    }

    @Test
    fun WireNamesMatchTheLauncher() {
        // launcher/src/TvLauncher/Remote/RemoteProtocol.cs, in its order: exact and case-sensitive.
        assertEquals(
            listOf("up", "down", "left", "right", "ok", "back", "home", "playPause", "volumeUp", "volumeDown", "menu", "nextTrack", "previousTrack", "mute"),
            RemoteKey.entries.map { it.wire },
        )
    }

    @Test
    fun MicMessages() {
        assertEquals("""{"v":1,"type":"micStart"}""", Protocol.micStart())
        assertEquals("""{"v":1,"type":"micStop"}""", Protocol.micStop())
    }

    @Test
    fun ParsesTheLauncherMessages() {
        // Exactly what RemoteProtocol.State and RemoteProtocol.Mic write.
        assertEquals(
            LauncherMessage.State("youtube", true, false),
            Protocol.parse("""{"v":1,"type":"state","app":"youtube","micAvailable":true}"""),
        )
        assertEquals(
            LauncherMessage.Mic(false, "timeout"),
            Protocol.parse("""{"v":1,"type":"mic","listening":false,"reason":"timeout"}"""),
        )
    }

    @Test
    fun ParsesNullsAsNull() {
        assertEquals(
            LauncherMessage.State(null, false, false),
            Protocol.parse("""{"v":1,"type":"state","app":null,"micAvailable":false}"""),
        )
        assertEquals(
            LauncherMessage.Mic(true, null),
            Protocol.parse("""{"v":1,"type":"mic","listening":true,"reason":null}"""),
        )
    }

    @Test
    fun RefusesJunkAndOtherVersions() {
        assertNull(Protocol.parse("junk"))
        assertNull(Protocol.parse(""))
        assertNull(Protocol.parse("[1]"))
        assertNull(Protocol.parse("""{"v":2,"type":"state","app":"youtube","micAvailable":true}"""))
        assertNull(Protocol.parse("""{"v":"1","type":"state","app":"youtube","micAvailable":true}"""))
        assertNull(Protocol.parse("""{"type":"state","app":"youtube","micAvailable":true}"""))
        assertNull(Protocol.parse("""{"v":1,"type":"power"}"""))
        assertNull(Protocol.parse("""{"v":1,"type":"state","app":"youtube","micAvailable":"yes"}"""))
        assertNull(Protocol.parse("""{"v":1,"type":"mic","reason":"timeout"}"""))
    }

    @Test
    fun mark_json() {
        assertEquals("""{"v":1,"type":"mark"}""", Protocol.mark())
    }

    @Test
    fun parse_state_with_mark() {
        assertEquals(
            LauncherMessage.State(null, false, true),
            Protocol.parse("""{"v":1,"type":"state","app":null,"micAvailable":false,"mark":true}"""),
        )
    }

    @Test
    fun parse_state_without_mark_is_false() {
        // An older launcher sends no mark field, so the button stays hidden.
        assertEquals(
            LauncherMessage.State("youtube", true, false),
            Protocol.parse("""{"v":1,"type":"state","app":"youtube","micAvailable":true}"""),
        )
    }

    @Test
    fun parse_marked() {
        assertEquals(
            LauncherMessage.Marked("saved"),
            Protocol.parse("""{"v":1,"type":"marked","trace":"saved"}"""),
        )
        assertNull(Protocol.parse("""{"v":1,"type":"marked"}"""))
    }

    @Test
    fun mark_texts() {
        assertEquals("Marked, trace saved", markText("saved"))
        assertEquals("Marked, trace busy", markText("busy"))
        assertEquals("Marked, no trace (off)", markText("off"))
        assertEquals("Marked, trace limit reached", markText("limit"))
        assertEquals("Marked, trace failed", markText("failed"))
        assertEquals("Marked, trace failed", markText("anything else"))
    }
}
