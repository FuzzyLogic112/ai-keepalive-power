package io.github.fuzzylogic112.aikeepalive.service

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ServiceInfo
import android.net.wifi.WifiManager
import android.os.BatteryManager
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import io.github.fuzzylogic112.aikeepalive.R
import io.github.fuzzylogic112.aikeepalive.data.PrefsStore
import io.github.fuzzylogic112.aikeepalive.ui.MainActivity
import java.util.concurrent.CopyOnWriteArrayList

data class LocalKeepAliveSnapshot(
    val serviceRunning: Boolean,
    val cpuLockHeld: Boolean,
    val wifiLockHeld: Boolean,
    val ultraLowLatencyWifi: Boolean,
    val pluggedIn: Boolean,
    val batteryPercent: Int
)

class KeepAliveService : Service() {

    private lateinit var prefs: PrefsStore
    private var cpuWakeLock: PowerManager.WakeLock? = null
    private var wifiLock: WifiManager.WifiLock? = null
    private var currentWifiLockMode: Int = -1
    private var powerReceiverRegistered = false
    private var foregroundStarted = false

    private val powerReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            evaluateLocksAndNotification()
        }
    }

    override fun onCreate() {
        super.onCreate()
        prefs = PrefsStore(this)
        createNotificationChannel()
        // Only listen to discrete AC plug/unplug events (no continuous ACTION_BATTERY_CHANGED wakeups)
        val filter = IntentFilter().apply {
            addAction(Intent.ACTION_POWER_CONNECTED)
            addAction(Intent.ACTION_POWER_DISCONNECTED)
        }
        ContextCompat.registerReceiver(this, powerReceiver, filter, ContextCompat.RECEIVER_NOT_EXPORTED)
        powerReceiverRegistered = true
        isRunning = true
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_STOP -> {
                prefs.serviceDesiredActive = false
                releaseLocks()
                stopForeground(STOP_FOREGROUND_REMOVE)
                stopSelf()
                return START_NOT_STICKY
            }
            ACTION_REFRESH -> {
                evaluateLocksAndNotification()
                return START_STICKY
            }
            else -> {
                prefs.serviceDesiredActive = true
                evaluateLocksAndNotification()
                return START_STICKY
            }
        }
    }

    override fun onDestroy() {
        releaseLocks()
        if (powerReceiverRegistered) {
            try {
                unregisterReceiver(powerReceiver)
            } catch (_: Exception) {
            }
            powerReceiverRegistered = false
        }
        isRunning = false
        val power = readBatteryInfo(this)
        updateSnapshot(
            LocalKeepAliveSnapshot(
                serviceRunning = false,
                cpuLockHeld = false,
                wifiLockHeld = false,
                ultraLowLatencyWifi = false,
                pluggedIn = power.first,
                batteryPercent = power.second
            )
        )
        KeepAliveTileService.requestTileSync(this)
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder? = null

    private fun evaluateLocksAndNotification() {
        val (plugged, pct) = readBatteryInfo(this)

        // Always acquire keep-alive locks regardless of charging state
        acquireCpuLock()
        val wantUltraLowLatency = prefs.keepWifiLock && prefs.ultraLowLatencyWifi
        if (prefs.keepWifiLock) {
            acquireWifiLock(wantUltraLowLatency)
        } else {
            releaseWifiLock()
        }

        val cpuHeld = cpuWakeLock?.isHeld == true
        val wifiHeld = wifiLock?.isHeld == true

        val snapshot = LocalKeepAliveSnapshot(
            serviceRunning = true,
            cpuLockHeld = cpuHeld,
            wifiLockHeld = wifiHeld,
            ultraLowLatencyWifi = wifiHeld && wantUltraLowLatency,
            pluggedIn = plugged,
            batteryPercent = pct
        )
        val changed = (snapshot != currentSnapshot)
        if (!changed && foregroundStarted) {
            return
        }
        updateSnapshot(snapshot)

        val notification = buildNotification(snapshot)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            startForeground(NOTIF_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
        } else {
            startForeground(NOTIF_ID, notification)
        }
        foregroundStarted = true
        KeepAliveTileService.requestTileSync(this)
    }

    @Suppress("WakelockTimeout")
    private fun acquireCpuLock() {
        if (cpuWakeLock?.isHeld == true) return
        val pm = getSystemService(Context.POWER_SERVICE) as PowerManager
        cpuWakeLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "AIKeepAlive:CpuWakeLock").apply {
            setReferenceCounted(false)
            acquire()
        }
    }

    @Suppress("DEPRECATION")
    private fun acquireWifiLock(ultraLowLatency: Boolean) {
        val targetMode = if (ultraLowLatency && Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            WifiManager.WIFI_MODE_FULL_LOW_LATENCY
        } else {
            WifiManager.WIFI_MODE_FULL_HIGH_PERF
        }
        if (wifiLock?.isHeld == true && currentWifiLockMode == targetMode) return
        releaseWifiLock()
        val wm = applicationContext.getSystemService(Context.WIFI_SERVICE) as WifiManager
        wifiLock = wm.createWifiLock(targetMode, "AIKeepAlive:WifiLock").apply {
            setReferenceCounted(false)
            acquire()
        }
        currentWifiLockMode = targetMode
    }

    private fun releaseWifiLock() {
        try {
            if (wifiLock?.isHeld == true) wifiLock?.release()
        } catch (_: Exception) {
        }
        wifiLock = null
        currentWifiLockMode = -1
    }

    private fun releaseLocks() {
        try {
            if (cpuWakeLock?.isHeld == true) cpuWakeLock?.release()
        } catch (_: Exception) {
        }
        cpuWakeLock = null
        releaseWifiLock()
    }

    private fun createNotificationChannel() {
        val nm = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        val channel = NotificationChannel(
            CHANNEL_ID,
            "AI 节点常驻保活服务",
            NotificationManager.IMPORTANCE_LOW
        ).apply {
            description = "保持本机安卓在任何供电状态下不被 Doze 深度休眠或断开 Wi-Fi"
            setShowBadge(false)
        }
        nm.createNotificationChannel(channel)
    }

    private fun buildNotification(s: LocalKeepAliveSnapshot): Notification {
        val openIntent = Intent(this, MainActivity::class.java)
        val openPi = PendingIntent.getActivity(
            this, 0, openIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val stopIntent = Intent(this, KeepAliveService::class.java).apply { action = ACTION_STOP }
        val stopPi = PendingIntent.getService(
            this, 1, stopIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val wifiDesc = when {
            !s.wifiLockHeld -> "关闭"
            s.ultraLowLatencyWifi -> "超低延迟"
            else -> "省电不断流"
        }
        val title = "AI 节点低功耗保活中（${if (s.pluggedIn) "已插电" else "电池"} ${s.batteryPercent}%）"
        val content = "CPU 锁：${if (s.cpuLockHeld) "生效" else "关闭"} · Wi-Fi 锁：$wifiDesc"

        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_bolt_24)
            .setContentTitle(title)
            .setContentText(content)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setContentIntent(openPi)
            .addAction(0, "停止保活", stopPi)
            .build()
    }

    companion object {
        const val CHANNEL_ID = "ai_keepalive_channel"
        const val NOTIF_ID = 20261
        const val ACTION_START = "io.github.fuzzylogic112.aikeepalive.START"
        const val ACTION_STOP = "io.github.fuzzylogic112.aikeepalive.STOP"
        const val ACTION_REFRESH = "io.github.fuzzylogic112.aikeepalive.REFRESH"

        @Volatile
        var isRunning: Boolean = false
            private set

        @Volatile
        var currentSnapshot: LocalKeepAliveSnapshot? = null
            private set

        private val listeners = CopyOnWriteArrayList<(LocalKeepAliveSnapshot) -> Unit>()

        fun addListener(l: (LocalKeepAliveSnapshot) -> Unit) {
            listeners.add(l)
        }

        fun removeListener(l: (LocalKeepAliveSnapshot) -> Unit) {
            listeners.remove(l)
        }

        private fun updateSnapshot(s: LocalKeepAliveSnapshot) {
            currentSnapshot = s
            for (l in listeners) {
                l(s)
            }
        }

        fun readBatteryInfo(context: Context): Pair<Boolean, Int> {
            val status = context.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
            val plugged = (status?.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) ?: 0) != 0
            val level = status?.getIntExtra(BatteryManager.EXTRA_LEVEL, -1) ?: -1
            val scale = status?.getIntExtra(BatteryManager.EXTRA_SCALE, 100) ?: 100
            val pct = if (level >= 0 && scale > 0) (level * 100) / scale else 100
            return plugged to pct
        }

        fun start(context: Context) {
            val intent = Intent(context, KeepAliveService::class.java).apply { action = ACTION_START }
            ContextCompat.startForegroundService(context, intent)
        }

        fun stop(context: Context) {
            if (!isRunning) return
            val intent = Intent(context, KeepAliveService::class.java).apply { action = ACTION_STOP }
            try {
                context.startService(intent)
            } catch (_: Exception) {
                try {
                    context.stopService(Intent(context, KeepAliveService::class.java))
                } catch (_: Exception) {
                }
            }
        }

        fun refresh(context: Context) {
            if (!isRunning) return
            val intent = Intent(context, KeepAliveService::class.java).apply { action = ACTION_REFRESH }
            context.startService(intent)
        }
    }
}
