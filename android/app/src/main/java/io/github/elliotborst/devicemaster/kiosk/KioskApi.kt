package io.github.elliotborst.devicemaster.kiosk

import java.net.InetAddress
import java.net.URI
import java.security.MessageDigest

/** What the kiosk shows and how. Brightness is a percentage, 0–100. */
data class DisplayState(
    val url: String,
    val brightness: Int,
    val screenOn: Boolean,
    val blackout: Boolean,
    val orientation: String = ORIENTATION_PORTRAIT,
) {
    /** The screen is actually lit only when it is on and Blackout is off. */
    val lit: Boolean get() = screenOn && !blackout

    fun with(u: DisplayUpdate) = DisplayState(
        url = u.url ?: url,
        brightness = u.brightness ?: brightness,
        screenOn = u.screenOn ?: screenOn,
        blackout = u.blackout ?: blackout,
        orientation = u.orientation ?: orientation,
    )

    fun toJson(): Map<String, Any?> =
        mapOf("url" to url, "brightness" to brightness, "screenOn" to screenOn, "blackout" to blackout, "lit" to lit, "orientation" to orientation)
}

/** A partial change to [DisplayState]; null fields are left as they are. */
data class DisplayUpdate(
    val url: String? = null,
    val brightness: Int? = null,
    val screenOn: Boolean? = null,
    val blackout: Boolean? = null,
    val orientation: String? = null,
)

const val ORIENTATION_PORTRAIT = "portrait"
const val ORIENTATION_LANDSCAPE = "landscape"
const val ORIENTATION_AUTO = "auto"
val ORIENTATIONS = setOf(ORIENTATION_PORTRAIT, ORIENTATION_LANDSCAPE, ORIENTATION_AUTO)

/** The device side of the API: the Android code implements it, the tests fake it. */
interface KioskDevice {
    fun info(): Map<String, Any?>
    fun status(): Map<String, Any?>
    fun display(): DisplayState
    fun apply(update: DisplayUpdate): DisplayState
    fun reload()
}

data class HttpResponse(val status: Int, val body: String) {
    companion object {
        fun json(status: Int, map: Map<String, Any?>) = HttpResponse(status, MiniJson.write(map))
        fun error(status: Int, message: String) = json(status, mapOf("error" to message))
    }
}

/**
 * The kiosk's HTTP API, the same shape as the fleet agent API (`/api/v1/`, bearer token), so the
 * hub can drive a tablet the way it drives a machine:
 * - `GET  /api/v1/info`    — name, platform, build, capabilities
 * - `GET  /api/v1/status`  — display state plus battery and charging
 * - `GET  /api/v1/display` — display state
 * - `PUT  /api/v1/display` — partial update: url, brightness (0–100), screenOn, blackout,
 *   orientation (portrait, landscape or auto = follow the tablet's sensor)
 * - `POST /api/v1/display/reload` — reload the page
 *
 * Only loopback and tailnet addresses (100.64.0.0/10, fd7a:115c:a1e0::/48) are served, and every
 * request needs `Authorization: Bearer <token>`. Without a token nothing is served.
 */
class KioskApi(private val device: KioskDevice, private val token: () -> String?) {

    fun handle(method: String, path: String, authorization: String?, remote: InetAddress, body: String): HttpResponse {
        if (!isAllowedClient(remote)) return HttpResponse.error(403, "forbidden")
        val expected = token() ?: return HttpResponse.error(503, "no token configured")
        if (!tokenMatches(authorization, expected)) return HttpResponse.error(401, "unauthorized")

        val route = path.substringBefore('?').trimEnd('/')
        return when (method to route) {
            "GET" to "/api/v1/info" -> HttpResponse.json(200, device.info())
            "GET" to "/api/v1/status" -> HttpResponse.json(200, device.status())
            "GET" to "/api/v1/display" -> HttpResponse.json(200, device.display().toJson())
            "PUT" to "/api/v1/display" -> {
                val update = try {
                    parseUpdate(body)
                } catch (e: IllegalArgumentException) {
                    return HttpResponse.error(400, e.message ?: "bad request")
                }
                HttpResponse.json(200, device.apply(update).toJson())
            }
            "POST" to "/api/v1/display/reload" -> { device.reload(); HttpResponse.json(202, mapOf("reloading" to true)) }
            else -> if (KNOWN_ROUTES.contains(route)) HttpResponse.error(405, "method not allowed")
                    else HttpResponse.error(404, "not found")
        }
    }

    companion object {
        const val MAX_BODY_BYTES = 64 * 1024
        const val MAX_URL_LENGTH = 2048
        private val KNOWN_ROUTES = setOf("/api/v1/info", "/api/v1/status", "/api/v1/display", "/api/v1/display/reload")

        /** Parses and validates a `PUT /api/v1/display` body. Throws IllegalArgumentException with a reason. */
        fun parseUpdate(body: String): DisplayUpdate {
            val map = try {
                MiniJson.parseObject(body)
            } catch (e: MiniJson.ParseException) {
                throw IllegalArgumentException("invalid JSON: ${e.message}")
            }
            val unknown = map.keys - setOf("url", "brightness", "screenOn", "blackout", "orientation")
            require(unknown.isEmpty()) { "unknown field: ${unknown.first()}" }

            val url = map["url"]?.let {
                require(it is String) { "url must be a string" }
                require(isAllowedUrl(it)) { "url must be an absolute http or https URL" }
                it
            }
            val brightness = map["brightness"]?.let {
                require(it is Long && it in 0..100) { "brightness must be a whole number from 0 to 100" }
                (it as Long).toInt()
            }
            val screenOn = map["screenOn"]?.let { require(it is Boolean) { "screenOn must be true or false" }; it as Boolean }
            val blackout = map["blackout"]?.let { require(it is Boolean) { "blackout must be true or false" }; it as Boolean }
            val orientation = map["orientation"]?.let {
                require(it is String && it in ORIENTATIONS) { "orientation must be portrait, landscape or auto" }
                it as String
            }
            return DisplayUpdate(url, brightness, screenOn, blackout, orientation)
        }

        fun isAllowedUrl(url: String): Boolean {
            if (url.length > MAX_URL_LENGTH) return false
            val u = try { URI(url) } catch (_: Exception) { return false }
            return (u.scheme == "http" || u.scheme == "https") && !u.host.isNullOrEmpty()
        }

        /** Loopback, or a Tailscale address: 100.64.0.0/10 (IPv4) or fd7a:115c:a1e0::/48 (IPv6). */
        fun isAllowedClient(address: InetAddress): Boolean {
            if (address.isLoopbackAddress) return true
            val b = address.address
            return when (b.size) {
                4 -> (b[0].toInt() and 0xFF) == 100 && (b[1].toInt() and 0xC0) == 0x40
                16 -> {
                    // An IPv4-mapped IPv6 address (::ffff:a.b.c.d) is judged by its IPv4 part.
                    val mapped = (0 until 10).all { b[it].toInt() == 0 } && (b[10].toInt() and 0xFF) == 0xFF && (b[11].toInt() and 0xFF) == 0xFF
                    if (mapped) isAllowedClient(InetAddress.getByAddress(b.copyOfRange(12, 16)))
                    else (b[0].toInt() and 0xFF) == 0xFD && (b[1].toInt() and 0xFF) == 0x7A && (b[2].toInt() and 0xFF) == 0x11 &&
                        (b[3].toInt() and 0xFF) == 0x5C && (b[4].toInt() and 0xFF) == 0xA1 && (b[5].toInt() and 0xFF) == 0xE0
                }
                else -> false
            }
        }

        /** Constant-time comparison of a `Bearer` header against the expected token. */
        fun tokenMatches(authorization: String?, expected: String): Boolean {
            if (expected.isEmpty() || authorization == null || !authorization.startsWith("Bearer ")) return false
            val presented = authorization.removePrefix("Bearer ").trim().toByteArray(Charsets.UTF_8)
            return MessageDigest.isEqual(presented, expected.toByteArray(Charsets.UTF_8))
        }

        /** Maps a brightness percentage to Android's 1–255 backlight scale; 0 % is the dimmest lit level, not off. */
        fun brightnessToSystem(percent: Int): Int = 1 + (percent.coerceIn(0, 100) * 254 + 50) / 100
    }
}
