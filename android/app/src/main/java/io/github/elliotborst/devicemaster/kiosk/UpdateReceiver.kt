package io.github.elliotborst.devicemaster.kiosk

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent

/**
 * Brings the kiosk back after the app is updated (`adb install -r`). Installing kills the old
 * process, and as the home app the kiosk would otherwise only return at the next reboot or Home
 * press, leaving the launcher on screen. A device-owner app may start an activity from the
 * background. A released tablet is left alone.
 */
class UpdateReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != Intent.ACTION_MY_PACKAGE_REPLACED) return
        if (!(context.applicationContext as KioskApp).controller.shouldLockTask) return
        context.startActivity(Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
    }
}
