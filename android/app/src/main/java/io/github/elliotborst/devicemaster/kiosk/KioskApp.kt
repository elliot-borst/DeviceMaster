package io.github.elliotborst.devicemaster.kiosk

import android.app.Application
import android.util.Log

/** Holds the controller and runs the API server for as long as the process lives. */
class KioskApp : Application() {
    lateinit var controller: KioskController
        private set
    private var server: MiniHttpServer? = null

    override fun onCreate() {
        super.onCreate()
        controller = KioskController(this)
        controller.applyKioskPolicies()
        val api = KioskApi(controller) { controller.token }
        server = MiniHttpServer(KioskController.API_PORT, KioskApi::isAllowedClient) { req, remote ->
            api.handle(req.method, req.path, req.headers["authorization"], remote, req.body)
        }.also {
            runCatching { it.start() }.onFailure { e -> Log.e(KioskController.TAG, "API server did not start", e) }
        }
    }
}
