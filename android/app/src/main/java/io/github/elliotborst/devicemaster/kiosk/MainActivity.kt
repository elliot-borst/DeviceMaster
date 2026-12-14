package io.github.elliotborst.devicemaster.kiosk

import android.annotation.SuppressLint
import android.app.Activity
import android.content.pm.ActivityInfo
import android.graphics.Bitmap
import android.graphics.Color
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.View
import android.view.WindowInsets
import android.view.WindowInsetsController
import android.view.WindowManager
import android.webkit.RenderProcessGoneDetail
import android.webkit.WebResourceError
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.FrameLayout
import android.window.OnBackInvokedDispatcher

/**
 * The kiosk screen: one full-screen WebView. It is the home activity and, as device owner,
 * runs in lock-task mode. A page that fails to load is retried with a growing delay (5 s to
 * 2 min); a crashed renderer gets a fresh WebView.
 */
class MainActivity : Activity() {
    private lateinit var controller: KioskController
    private lateinit var root: FrameLayout
    private var web: WebView? = null
    private var loadedUrl: String? = null
    private val handler = Handler(Looper.getMainLooper())
    private var retryDelayMs = RETRY_MIN_MS
    private var lastLoadFailed = false
    private val retry = Runnable { web?.reload() }

    private val onState: (DisplayState) -> Unit = { applyState(it) }
    private val onReload: () -> Unit = { retryDelayMs = RETRY_MIN_MS; web?.reload() }
    private val onPolicy: () -> Unit = { updateLockTask() }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        controller = (application as KioskApp).controller
        setShowWhenLocked(true)
        setTurnScreenOn(true)
        root = FrameLayout(this).apply { setBackgroundColor(Color.BLACK) }
        setContentView(root)
        newWebView()
        if (Build.VERSION.SDK_INT >= 33) {
            onBackInvokedDispatcher.registerOnBackInvokedCallback(OnBackInvokedDispatcher.PRIORITY_DEFAULT) { }
        }
        controller.addListener(onState)
        controller.addReloadListener(onReload)
        controller.policyListeners += onPolicy
    }

    override fun onResume() {
        super.onResume()
        hideSystemBars()
        controller.applyKioskPolicies()
        updateLockTask()
        val s = controller.display()
        applyState(s)
        controller.applyToDevice(s)
    }

    override fun onDestroy() {
        controller.removeListener(onState)
        controller.removeReloadListener(onReload)
        controller.policyListeners -= onPolicy
        handler.removeCallbacksAndMessages(null)
        web?.destroy()
        super.onDestroy()
    }

    @Deprecated("Back does nothing in the kiosk")
    @Suppress("DEPRECATION")
    override fun onBackPressed() { }

    private fun updateLockTask() {
        runCatching { if (controller.shouldLockTask) startLockTask() else stopLockTask() }
    }

    private fun applyState(s: DisplayState) {
        requestedOrientation = when (s.orientation) {
            ORIENTATION_LANDSCAPE -> ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
            ORIENTATION_AUTO -> ActivityInfo.SCREEN_ORIENTATION_FULL_SENSOR
            else -> ActivityInfo.SCREEN_ORIENTATION_PORTRAIT
        }
        val attrs = window.attributes
        attrs.screenBrightness = KioskApi.brightnessToSystem(s.brightness) / 255f
        window.attributes = attrs
        if (s.lit) window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        else window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        root.visibility = if (s.lit) View.VISIBLE else View.INVISIBLE
        if (s.url != loadedUrl) {
            loadedUrl = s.url
            retryDelayMs = RETRY_MIN_MS
            handler.removeCallbacks(retry)
            web?.loadUrl(s.url)
        }
    }

    @SuppressLint("SetJavaScriptEnabled")
    private fun newWebView() {
        web?.let { root.removeView(it); it.destroy() }
        val w = WebView(this)
        w.setBackgroundColor(Color.BLACK)
        w.settings.apply {
            javaScriptEnabled = true
            domStorageEnabled = true
            mediaPlaybackRequiresUserGesture = false
            setSupportZoom(false)
        }
        w.webViewClient = object : WebViewClient() {
            override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest) = false

            override fun onPageStarted(view: WebView, url: String, favicon: Bitmap?) { lastLoadFailed = false }

            // WebView also "finishes" its error page, so only a load that didn't fail resets the backoff.
            override fun onPageFinished(view: WebView, url: String) { if (!lastLoadFailed) retryDelayMs = RETRY_MIN_MS }

            override fun onReceivedError(view: WebView, request: WebResourceRequest, error: WebResourceError) {
                if (!request.isForMainFrame) return
                lastLoadFailed = true
                handler.removeCallbacks(retry)
                handler.postDelayed(retry, retryDelayMs)
                retryDelayMs = (retryDelayMs * 2).coerceAtMost(RETRY_MAX_MS)
            }

            override fun onRenderProcessGone(view: WebView, detail: RenderProcessGoneDetail): Boolean {
                loadedUrl = null
                handler.post { newWebView(); applyState(controller.display()) }
                return true
            }
        }
        root.addView(w, FrameLayout.LayoutParams(FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT))
        web = w
        loadedUrl = null
    }

    private fun hideSystemBars() {
        window.insetsController?.let {
            it.hide(WindowInsets.Type.systemBars())
            it.systemBarsBehavior = WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        }
    }

    private companion object {
        const val RETRY_MIN_MS = 5_000L
        const val RETRY_MAX_MS = 120_000L
    }
}
