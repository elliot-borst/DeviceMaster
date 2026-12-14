package io.github.elliotborst.devicemaster.kiosk

import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.io.OutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.util.concurrent.Executors
import java.util.concurrent.Semaphore

data class HttpRequest(val method: String, val path: String, val headers: Map<String, String>, val body: String)

/**
 * A deliberately small HTTP/1.1 server for the kiosk API: one request per connection, bounded
 * header and body sizes, one deadline for the whole request, and a cap on concurrent
 * connections, so a flood of slow or oversized requests can't tie the tablet up. Clients that
 * [allowClient] refuses are closed at accept, before they take a connection slot.
 */
class MiniHttpServer(
    private val port: Int,
    private val allowClient: (InetAddress) -> Boolean,
    private val handler: (HttpRequest, InetAddress) -> HttpResponse,
) {
    private val pool = Executors.newFixedThreadPool(MAX_CONNECTIONS)
    private val slots = Semaphore(MAX_CONNECTIONS)
    @Volatile private var socket: ServerSocket? = null

    fun start() {
        val server = ServerSocket(port)
        socket = server
        Thread({
            while (!server.isClosed) {
                val client = try {
                    server.accept()
                } catch (_: Exception) {
                    // A transient failure (e.g. out of file descriptors) must not end the API for good.
                    if (server.isClosed) break
                    Thread.sleep(ACCEPT_RETRY_MS)
                    continue
                }
                if (!allowClient(client.inetAddress) || !slots.tryAcquire()) { runCatching { client.close() }; continue }
                pool.execute { try { serve(client) } finally { slots.release() } }
            }
        }, "kiosk-api-accept").apply { isDaemon = true }.start()
    }

    fun stop() { runCatching { socket?.close() }; pool.shutdownNow() }

    private fun serve(client: Socket) = client.use {
        it.soTimeout = READ_TIMEOUT_MS
        val response = try {
            val deadline = System.nanoTime() + REQUEST_DEADLINE_MS * 1_000_000
            val request = readRequest(BufferedInputStream(it.getInputStream()), deadline)
            if (request == null) HttpResponse.error(400, "bad request") else handler(request, it.inetAddress)
        } catch (e: RequestTooLarge) {
            HttpResponse.error(413, "request too large")
        } catch (_: SocketTimeoutException) {
            return@use
        } catch (_: Exception) {
            HttpResponse.error(500, "internal error")
        }
        runCatching { writeResponse(it.getOutputStream(), response) }
    }

    class RequestTooLarge : Exception()

    companion object {
        const val MAX_CONNECTIONS = 8
        const val READ_TIMEOUT_MS = 5_000
        const val REQUEST_DEADLINE_MS = 10_000L
        const val ACCEPT_RETRY_MS = 250L
        const val MAX_HEADER_BYTES = 8 * 1024

        /**
         * Reads one request. Null when it is malformed; throws [RequestTooLarge] past the size
         * limits and [SocketTimeoutException] once [deadlineNanos] (System.nanoTime) has passed, so
         * a client trickling one byte at a time can't hold a connection for long.
         */
        fun readRequest(input: InputStream, deadlineNanos: Long = Long.MAX_VALUE): HttpRequest? {
            val head = readHead(input, deadlineNanos) ?: return null
            val lines = head.split("\r\n")
            val parts = lines.first().split(' ')
            if (parts.size != 3 || !parts[2].startsWith("HTTP/1.")) return null
            val headers = HashMap<String, String>()
            for (line in lines.drop(1)) {
                if (line.isEmpty()) continue
                val colon = line.indexOf(':')
                if (colon <= 0) return null
                headers[line.substring(0, colon).trim().lowercase()] = line.substring(colon + 1).trim()
            }
            if (headers.containsKey("transfer-encoding")) return null
            val length = headers["content-length"]?.let { it.toIntOrNull() ?: return null } ?: 0
            if (length < 0) return null
            if (length > KioskApi.MAX_BODY_BYTES) throw RequestTooLarge()
            val body = ByteArray(length)
            var read = 0
            while (read < length) {
                checkDeadline(deadlineNanos)
                val n = input.read(body, read, length - read)
                if (n < 0) return null
                read += n
            }
            return HttpRequest(parts[0], parts[1], headers, String(body, Charsets.UTF_8))
        }

        private fun checkDeadline(deadlineNanos: Long) {
            if (System.nanoTime() - deadlineNanos > 0) throw SocketTimeoutException("request deadline passed")
        }

        private fun readHead(input: InputStream, deadlineNanos: Long): String? {
            val out = ByteArrayOutputStream()
            var last4 = 0
            while (true) {
                checkDeadline(deadlineNanos)
                val b = input.read()
                if (b < 0) return null
                out.write(b)
                last4 = (last4 shl 8) or b
                if (last4 == 0x0D0A0D0A) return String(out.toByteArray(), 0, out.size() - 4, Charsets.ISO_8859_1)
                if (out.size() > MAX_HEADER_BYTES) throw RequestTooLarge()
            }
        }

        fun writeResponse(out: OutputStream, r: HttpResponse) {
            val body = r.body.toByteArray(Charsets.UTF_8)
            val head = "HTTP/1.1 ${r.status} ${reason(r.status)}\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                "Content-Length: ${body.size}\r\n" +
                "Cache-Control: no-store\r\n" +
                "Connection: close\r\n\r\n"
            out.write(head.toByteArray(Charsets.ISO_8859_1))
            out.write(body)
            out.flush()
        }

        private fun reason(status: Int) = when (status) {
            200 -> "OK"
            202 -> "Accepted"
            400 -> "Bad Request"
            401 -> "Unauthorized"
            403 -> "Forbidden"
            404 -> "Not Found"
            405 -> "Method Not Allowed"
            413 -> "Payload Too Large"
            503 -> "Service Unavailable"
            else -> "Error"
        }
    }
}
