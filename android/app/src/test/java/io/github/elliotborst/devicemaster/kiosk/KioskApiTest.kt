package io.github.elliotborst.devicemaster.kiosk

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.net.InetAddress

class KioskApiTest {
    private class FakeDevice : KioskDevice {
        var state = DisplayState("https://example.test/", 60, screenOn = true, blackout = false)
        var reloads = 0
        override fun info() = mapOf<String, Any?>("platform" to "android-kiosk")
        override fun status() = state.toJson()
        override fun display() = state
        override fun apply(update: DisplayUpdate) = state.with(update).also { state = it }
        override fun reload() { reloads++ }
    }

    private val tailnet = InetAddress.getByName("100.101.102.103")
    private val lan = InetAddress.getByName("192.168.1.20")
    private val auth = "Bearer secret-token"
    private val device = FakeDevice()
    private val api = KioskApi(device) { "secret-token" }

    @Test fun `serves tailnet and loopback clients only`() {
        assertTrue(KioskApi.isAllowedClient(InetAddress.getByName("100.64.0.1")))
        assertTrue(KioskApi.isAllowedClient(InetAddress.getByName("100.127.255.254")))
        assertTrue(KioskApi.isAllowedClient(InetAddress.getByName("127.0.0.1")))
        assertTrue(KioskApi.isAllowedClient(InetAddress.getByName("::1")))
        assertTrue(KioskApi.isAllowedClient(InetAddress.getByName("fd7a:115c:a1e0::1234")))
        assertTrue(KioskApi.isAllowedClient(InetAddress.getByAddress(byteArrayOf(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, -1, -1, 100, 100, 1, 1))))
        assertFalse(KioskApi.isAllowedClient(InetAddress.getByName("100.63.255.255")))
        assertFalse(KioskApi.isAllowedClient(InetAddress.getByName("100.128.0.1")))
        assertFalse(KioskApi.isAllowedClient(lan))
        assertFalse(KioskApi.isAllowedClient(InetAddress.getByName("fd7a:115c:a1e1::1")))
        assertFalse(KioskApi.isAllowedClient(InetAddress.getByAddress(byteArrayOf(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, -1, -1, -64, -88, 1, 1))))
    }

    @Test fun `rejects LAN clients before checking the token`() {
        assertEquals(403, api.handle("GET", "/api/v1/info", auth, lan, "").status)
    }

    @Test fun `needs the right bearer token`() {
        assertEquals(401, api.handle("GET", "/api/v1/info", null, tailnet, "").status)
        assertEquals(401, api.handle("GET", "/api/v1/info", "Bearer wrong", tailnet, "").status)
        assertEquals(401, api.handle("GET", "/api/v1/info", "secret-token", tailnet, "").status)
        assertEquals(200, api.handle("GET", "/api/v1/info", auth, tailnet, "").status)
    }

    @Test fun `serves nothing without a token`() {
        val noToken = KioskApi(device) { null }
        assertEquals(503, noToken.handle("GET", "/api/v1/info", auth, tailnet, "").status)
        assertFalse(KioskApi.tokenMatches("Bearer ", ""))
    }

    @Test fun `put display applies a partial update`() {
        val r = api.handle("PUT", "/api/v1/display", auth, tailnet, """{"brightness":25,"blackout":true}""")
        assertEquals(200, r.status)
        assertEquals(DisplayState("https://example.test/", 25, screenOn = true, blackout = true), device.state)
        assertFalse(device.state.lit)
        assertTrue(r.body.contains("\"lit\":false"))
    }

    @Test fun `put display rejects bad values`() {
        for (body in listOf(
            """{"brightness":101}""", """{"brightness":-1}""", """{"brightness":50.5}""", """{"brightness":"50"}""",
            """{"url":"javascript:alert(1)"}""", """{"url":"file:///sdcard/x"}""", """{"url":"/relative"}""",
            """{"screenOn":"yes"}""", """{"volume":3}""", """{"orientation":"sideways"}""", """{"orientation":true}""", """not json""", """{"url":{"nested":1}}""",
        )) {
            assertEquals(body, 400, api.handle("PUT", "/api/v1/display", auth, tailnet, body).status)
        }
        assertEquals(60, device.state.brightness)
    }

    @Test fun `orientation can be set and defaults to portrait`() {
        assertEquals("portrait", device.state.orientation)
        assertEquals(200, api.handle("PUT", "/api/v1/display", auth, tailnet, """{"orientation":"landscape"}""").status)
        assertEquals("landscape", device.state.orientation)
        assertEquals(DisplayUpdate(orientation = "auto"), KioskApi.parseUpdate("""{"orientation":"auto"}"""))
    }

    @Test fun `reload and unknown routes`() {
        assertEquals(202, api.handle("POST", "/api/v1/display/reload", auth, tailnet, "").status)
        assertEquals(1, device.reloads)
        assertEquals(405, api.handle("DELETE", "/api/v1/display", auth, tailnet, "").status)
        assertEquals(404, api.handle("GET", "/api/v1/nope", auth, tailnet, "").status)
        assertEquals(200, api.handle("GET", "/api/v1/status/?x=1", auth, tailnet, "").status)
    }

    @Test fun `brightness maps onto 1 to 255`() {
        assertEquals(1, KioskApi.brightnessToSystem(0))
        assertEquals(128, KioskApi.brightnessToSystem(50))
        assertEquals(255, KioskApi.brightnessToSystem(100))
        assertEquals(255, KioskApi.brightnessToSystem(500))
    }

    @Test fun `json round trip and escaping`() {
        val m = MiniJson.parseObject("""{"a":"x\"yA","b":true,"c":null,"d":-12,"e":1.5}""")
        assertEquals(mapOf("a" to "x\"yA", "b" to true, "c" to null, "d" to -12L, "e" to 1.5), m)
        assertEquals("{\"s\":\"\\u003cscript\\u003e\",\"n\":3,\"l\":[1,\"two\"]}", MiniJson.write(mapOf("s" to "<script>", "n" to 3, "l" to listOf(1, "two"))))
        try { MiniJson.parseObject("""{"a":1} x"""); fail() } catch (_: MiniJson.ParseException) { }
        try { MiniJson.parseObject("""{"a":[1]}"""); fail() } catch (_: MiniJson.ParseException) { }
    }

    @Test fun `http request parsing`() {
        val raw = "PUT /api/v1/display HTTP/1.1\r\nHost: x\r\nAuthorization: Bearer t\r\nContent-Length: 4\r\n\r\n{}xx"
        val r = MiniHttpServer.readRequest(ByteArrayInputStream(raw.toByteArray()))!!
        assertEquals("PUT", r.method)
        assertEquals("/api/v1/display", r.path)
        assertEquals("Bearer t", r.headers["authorization"])
        assertEquals("{}xx", r.body)

        assertNull(MiniHttpServer.readRequest(ByteArrayInputStream("garbage\r\n\r\n".toByteArray())))
        assertNull(MiniHttpServer.readRequest(ByteArrayInputStream("POST / HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n".toByteArray())))
        assertNull(MiniHttpServer.readRequest(ByteArrayInputStream("POST / HTTP/1.1\r\nContent-Length: 10\r\n\r\nshort".toByteArray())))
        try {
            MiniHttpServer.readRequest(ByteArrayInputStream("POST / HTTP/1.1\r\nContent-Length: 999999\r\n\r\n".toByteArray()))
            fail()
        } catch (_: MiniHttpServer.RequestTooLarge) { }
        try {
            MiniHttpServer.readRequest(ByteArrayInputStream(("GET / HTTP/1.1\r\nX: " + "a".repeat(10_000)).toByteArray()))
            fail()
        } catch (_: MiniHttpServer.RequestTooLarge) { }
    }

    @Test fun `a request past its deadline is dropped`() {
        val raw = "GET /api/v1/info HTTP/1.1\r\nHost: x\r\n\r\n"
        try {
            MiniHttpServer.readRequest(ByteArrayInputStream(raw.toByteArray()), System.nanoTime() - 1)
            fail()
        } catch (_: java.net.SocketTimeoutException) { }
        val ok = MiniHttpServer.readRequest(ByteArrayInputStream(raw.toByteArray()), System.nanoTime() + 5_000_000_000)
        assertEquals("/api/v1/info", ok!!.path)
    }

    @Test fun `http response is framed`() {
        val out = ByteArrayOutputStream()
        MiniHttpServer.writeResponse(out, HttpResponse.error(401, "unauthorized"))
        val s = out.toString(Charsets.UTF_8)
        assertTrue(s.startsWith("HTTP/1.1 401 Unauthorized\r\n"))
        assertTrue(s.endsWith("\r\n\r\n{\"error\":\"unauthorized\"}"))
    }
}
