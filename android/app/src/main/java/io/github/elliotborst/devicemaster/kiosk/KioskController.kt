package io.github.elliotborst.devicemaster.kiosk

import android.Manifest
import android.app.admin.DevicePolicyManager
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.BatteryManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.provider.Settings
import android.util.Base64
import android.util.Log
import java.security.SecureRandom

/**
 * The kiosk's state and the device side of the API. State lives in SharedPreferences so it
 * survives reboots; the activity listens for changes and applies them to its window.
 */
class KioskController(private val context: Context) : KioskDevice {
    private val prefs = context.getSharedPreferences("kiosk", Context.MODE_PRIVATE)
    private val dpm = context.getSystemService(DevicePolicyManager::class.java)
    private val admin = ComponentName(context, AdminReceiver::class.java)
    private val main = Handler(Looper.getMainLooper())
    private val listeners = mutableListOf<(DisplayState) -> Unit>()
    private val reloadListeners = mutableListOf<() -> Unit>()

    val isDeviceOwner: Boolean get() = dpm.isDeviceOwnerApp(context.packageName)

    /** The API token, made on first start. The hub's copy comes from the SHOW_TOKEN broadcast over adb. */
    val token: String
        get() = prefs.getString(KEY_TOKEN, null) ?: synchronized(this) {
            prefs.getString(KEY_TOKEN, null) ?: ByteArray(32).also { SecureRandom().nextBytes(it) }
                .let { Base64.encodeToString(it, Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP) }
                .also { prefs.edit().putString(KEY_TOKEN, it).commit() }
        }

    @Synchronized
    override fun display() = DisplayState(
        url = prefs.getString(KEY_URL, null) ?: DEFAULT_URL,
        brightness = prefs.getInt(KEY_BRIGHTNESS, 100), // full: Android's scale is not linear, so 60 % already looks dim
        screenOn = prefs.getBoolean(KEY_SCREEN_ON, true),
        blackout = prefs.getBoolean(KEY_BLACKOUT, false),
        orientation = prefs.getString(KEY_ORIENTATION, null)?.takeIf { it in ORIENTATIONS } ?: ORIENTATION_PORTRAIT,
    )

    override fun apply(update: DisplayUpdate): DisplayState = synchronized(this) {
        display().with(update).also {
            prefs.edit()
                .putString(KEY_URL, it.url)
                .putInt(KEY_BRIGHTNESS, it.brightness)
                .putBoolean(KEY_SCREEN_ON, it.screenOn)
                .putBoolean(KEY_BLACKOUT, it.blackout)
                .putString(KEY_ORIENTATION, it.orientation)
                .commit()
            // Posted under the lock so the main thread applies updates in the order they were saved.
            main.post { applyToDevice(it); listeners.forEach { l -> l(it) } }
        }
    }

    override fun reload() { main.post { reloadListeners.forEach { it() } } }

    fun addListener(l: (DisplayState) -> Unit) { listeners += l }
    fun removeListener(l: (DisplayState) -> Unit) { listeners -= l }
    fun addReloadListener(l: () -> Unit) { reloadListeners += l }
    fun removeReloadListener(l: () -> Unit) { reloadListeners -= l }

    /** Brightness and screen power. Window-level brightness is applied by the activity. */
    fun applyToDevice(s: DisplayState) {
        if (isDeviceOwner) {
            runCatching {
                dpm.setSystemSetting(admin, Settings.System.SCREEN_BRIGHTNESS_MODE, Settings.System.SCREEN_BRIGHTNESS_MODE_MANUAL.toString())
                dpm.setSystemSetting(admin, Settings.System.SCREEN_BRIGHTNESS, KioskApi.brightnessToSystem(s.brightness).toString())
            }.onFailure { Log.w(TAG, "brightness", it) }
        }
        val pm = context.getSystemService(PowerManager::class.java)
        if (s.lit && !pm.isInteractive) wake()
        if (!s.lit && pm.isInteractive && isDeviceOwner) runCatching { dpm.lockNow() }.onFailure { Log.w(TAG, "lockNow", it) }
    }

    @Suppress("DEPRECATION") // the only way to turn the screen on from code; held for a moment only
    private fun wake() {
        val pm = context.getSystemService(PowerManager::class.java)
        pm.newWakeLock(PowerManager.SCREEN_BRIGHT_WAKE_LOCK or PowerManager.ACQUIRE_CAUSES_WAKEUP, "devicemaster:wake")
            .acquire(3_000)
    }

    /** Device-owner policies that make this a kiosk. Safe to run on every start. */
    fun applyKioskPolicies() {
        if (!isDeviceOwner || released) return
        runCatching {
            dpm.setLockTaskPackages(admin, arrayOf(context.packageName))
            dpm.setLockTaskFeatures(admin, DevicePolicyManager.LOCK_TASK_FEATURE_GLOBAL_ACTIONS)
            val home = IntentFilter(Intent.ACTION_MAIN).apply {
                addCategory(Intent.CATEGORY_HOME)
                addCategory(Intent.CATEGORY_DEFAULT)
            }
            dpm.addPersistentPreferredActivity(admin, home, ComponentName(context, MainActivity::class.java))
            dpm.setKeyguardDisabled(admin, true)
            dpm.setStatusBarDisabled(admin, true)
            // Stay awake on AC, USB and wireless power; Blackout and screen-off still switch it off.
            dpm.setGlobalSetting(admin, Settings.Global.STAY_ON_WHILE_PLUGGED_IN, "7")
            // Samsung won't let an app with notifications off turn the screen on, so allow ours.
            dpm.setPermissionGrantState(admin, context.packageName, Manifest.permission.POST_NOTIFICATIONS,
                DevicePolicyManager.PERMISSION_GRANT_STATE_GRANTED)
        }.onFailure { Log.w(TAG, "kiosk policies", it) }
    }

    /** Undoes [applyKioskPolicies] and, if asked, gives up device ownership (decommissioning). */
    @Suppress("DEPRECATION") // clearDeviceOwnerApp is still the only way for an owner to step down by itself
    fun release(removeOwner: Boolean) {
        if (!isDeviceOwner) return
        prefs.edit().putBoolean(KEY_RELEASED, true).commit()
        runCatching {
            dpm.clearPackagePersistentPreferredActivities(admin, context.packageName)
            dpm.setStatusBarDisabled(admin, false)
            dpm.setKeyguardDisabled(admin, false)
            dpm.setGlobalSetting(admin, Settings.Global.STAY_ON_WHILE_PLUGGED_IN, "0")
            dpm.setLockTaskPackages(admin, arrayOf())
            if (removeOwner) dpm.clearDeviceOwnerApp(context.packageName)
        }.onFailure { Log.w(TAG, "release", it) }
        main.post { policyListeners.forEach { it() } }
    }

    /** Told when RELEASE or LOCK changes whether the kiosk lock should be on. */
    val policyListeners = mutableListOf<() -> Unit>()

    /** True after a RELEASE, until a LOCK: the kiosk rules stay off so the tablet can be serviced. */
    val released: Boolean get() = prefs.getBoolean(KEY_RELEASED, false)

    /** Ends a RELEASE: turns the kiosk rules back on. */
    fun lock() {
        prefs.edit().putBoolean(KEY_RELEASED, false).commit()
        applyKioskPolicies()
        main.post { policyListeners.forEach { it() } }
    }

    /** Whether the activity should be in lock-task mode now. */
    val shouldLockTask: Boolean get() = isDeviceOwner && !released

    override fun info(): Map<String, Any?> = mapOf(
        "name" to (Settings.Global.getString(context.contentResolver, Settings.Global.DEVICE_NAME) ?: Build.MODEL),
        "platform" to "android-kiosk",
        "version" to BuildConfig.VERSION_NAME,
        "model" to Build.MODEL,
        "android" to Build.VERSION.RELEASE,
        "deviceOwner" to isDeviceOwner,
        "apiVersion" to 1,
        "capabilities" to listOf("display.url", "display.brightness", "display.screen", "display.blackout", "display.reload", "display.orientation"),
    )

    override fun status(): Map<String, Any?> {
        val battery = context.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        val level = battery?.getIntExtra(BatteryManager.EXTRA_LEVEL, -1) ?: -1
        val scale = battery?.getIntExtra(BatteryManager.EXTRA_SCALE, -1) ?: -1
        val plugged = (battery?.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) ?: 0) != 0
        return display().toJson() + mapOf(
            "batteryPercent" to if (level >= 0 && scale > 0) level * 100 / scale else null,
            "charging" to plugged,
            "interactive" to context.getSystemService(PowerManager::class.java).isInteractive,
            "version" to BuildConfig.VERSION_NAME,
        )
    }

    companion object {
        const val TAG = "DeviceMasterKiosk"
        const val API_PORT = 27004
        const val DEFAULT_URL = "about:blank"
        private const val KEY_TOKEN = "token"
        private const val KEY_URL = "url"
        private const val KEY_BRIGHTNESS = "brightness"
        private const val KEY_SCREEN_ON = "screenOn"
        private const val KEY_BLACKOUT = "blackout"
        private const val KEY_ORIENTATION = "orientation"
        private const val KEY_RELEASED = "released"
    }
}
