package io.github.fuzzylogic112.aikeepalive.service

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import androidx.core.app.NotificationCompat
import io.github.fuzzylogic112.aikeepalive.R
import io.github.fuzzylogic112.aikeepalive.data.PrefsStore
import io.github.fuzzylogic112.aikeepalive.ui.MainActivity

class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent?) {
        if (intent?.action != Intent.ACTION_BOOT_COMPLETED) return
        val prefs = PrefsStore(context)
        if (!prefs.autoStartOnBoot || !prefs.serviceDesiredActive) return

        try {
            KeepAliveService.start(context)
        } catch (_: Exception) {
            // Android 14+/OEM restrictions can block background FGS start at boot;
            // fail safely and surface a one-tap notification instead of crashing.
            postResumePromptNotification(context)
        }
    }

    private fun postResumePromptNotification(context: Context) {
        try {
            val nm = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            val ch = NotificationChannel(
                KeepAliveService.CHANNEL_ID,
                "AI 节点常驻保活服务",
                NotificationManager.IMPORTANCE_LOW
            )
            nm.createNotificationChannel(ch)

            val launch = Intent(context, MainActivity::class.java).apply {
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)
                putExtra(MainActivity.EXTRA_AUTO_START_KEEPALIVE, true)
            }
            val pi = PendingIntent.getActivity(
                context,
                20263,
                launch,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
            )
            val notif = NotificationCompat.Builder(context, KeepAliveService.CHANNEL_ID)
                .setSmallIcon(R.drawable.ic_bolt_24)
                .setContentTitle("系统限制开机自动拉起保活服务")
                .setContentText("点击此处一键恢复 AI 节点保活")
                .setAutoCancel(true)
                .setContentIntent(pi)
                .build()
            nm.notify(20264, notif)
        } catch (_: Exception) {
        }
    }
}
