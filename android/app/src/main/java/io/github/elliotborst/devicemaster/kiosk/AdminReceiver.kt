package io.github.elliotborst.devicemaster.kiosk

import android.app.admin.DeviceAdminReceiver
import android.content.Context
import android.content.Intent

/**
 * Device-admin component; `dpm set-device-owner` names it to make the app the device owner.
 * The kiosk policies are applied the moment that happens: a device-owner app can't be
 * force-stopped, so waiting for the next process start would leave them off. Becoming the owner
 * also ends any earlier RELEASE, so a decommissioned tablet that is provisioned again is locked.
 */
class AdminReceiver : DeviceAdminReceiver() {
    override fun onEnabled(context: Context, intent: Intent) {
        (context.applicationContext as KioskApp).controller.lock()
    }
}
