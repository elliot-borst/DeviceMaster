package io.github.elliotborst.devicemaster.kiosk

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent

/**
 * Maintenance over adb. The manifest protects this receiver with android.permission.DUMP, which
 * the adb shell holds and ordinary apps can't get, so only someone with adb access can use it:
 *
 *     adb shell am broadcast -n <pkg>/.ShellReceiver -a <pkg>.SHOW_TOKEN
 *     adb shell am broadcast -n <pkg>/.ShellReceiver -a <pkg>.SET_URL --es url https://…
 *     adb shell am broadcast -n <pkg>/.ShellReceiver -a <pkg>.RELEASE [--ez removeOwner true]
 *     adb shell am broadcast -n <pkg>/.ShellReceiver -a <pkg>.LOCK
 *
 * SHOW_TOKEN answers in the broadcast's result data (the hub's copy of the API token).
 * RELEASE lifts the kiosk lock until LOCK (it survives reboots); with removeOwner it also gives up
 * device ownership.
 */
class ShellReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val controller = (context.applicationContext as KioskApp).controller
        val pkg = context.packageName
        when (intent.action) {
            "$pkg.SHOW_TOKEN" -> { resultCode = 1; resultData = controller.token }
            "$pkg.SET_URL" -> {
                val url = intent.getStringExtra("url")
                if (url != null && KioskApi.isAllowedUrl(url)) {
                    controller.apply(DisplayUpdate(url = url)); resultCode = 1; resultData = "ok"
                } else {
                    resultCode = 0; resultData = "url must be an absolute http or https URL"
                }
            }
            "$pkg.LOCK" -> { controller.lock(); resultCode = 1; resultData = "locked" }
            "$pkg.RELEASE" -> {
                controller.release(intent.getBooleanExtra("removeOwner", false)); resultCode = 1; resultData = "released"
            }
        }
    }
}
