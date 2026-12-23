package io.github.fuzzylogic112.aikeepalive.service

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import io.github.fuzzylogic112.aikeepalive.data.PrefsStore

class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent?) {
        if (intent?.action != Intent.ACTION_BOOT_COMPLETED) return
        val prefs = PrefsStore(context)
        if (prefs.autoStartOnBoot && prefs.serviceDesiredActive) {
            KeepAliveService.start(context)
        }
    }
}
