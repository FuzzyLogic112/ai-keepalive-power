package io.github.fuzzylogic112.aikeepalive.service

import android.annotation.SuppressLint
import android.app.PendingIntent
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.os.Build
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import io.github.fuzzylogic112.aikeepalive.ui.MainActivity

class KeepAliveTileService : TileService() {

    override fun onStartListening() {
        super.onStartListening()
        syncTileUi()
    }

    override fun onClick() {
        super.onClick()
        if (KeepAliveService.isRunning) {
            try {
                KeepAliveService.stop(this)
            } catch (_: Exception) {
            }
            syncTileUi()
            return
        }

        // On Android 12-14 (targetSdk 34), starting a foreground service directly from a QS tile
        // can throw ForegroundServiceStartNotAllowedException unless battery-exempt.
        // Try direct start first; on any restriction (or when locked), fall back to foreground Activity launch.
        val startAction = Runnable {
            try {
                KeepAliveService.start(this)
                syncTileUi()
            } catch (_: Exception) {
                launchActivityToStartService()
            }
        }

        if (isLocked) {
            unlockAndRun(startAction)
        } else {
            startAction.run()
        }
    }

    @SuppressLint("StartActivityAndCollapseDeprecated")
    private fun launchActivityToStartService() {
        val intent = Intent(this, MainActivity::class.java).apply {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)
            putExtra(MainActivity.EXTRA_AUTO_START_KEEPALIVE, true)
        }
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                val pi = PendingIntent.getActivity(
                    this,
                    20262,
                    intent,
                    PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
                )
                startActivityAndCollapse(pi)
            } else {
                @Suppress("DEPRECATION")
                startActivityAndCollapse(intent)
            }
        } catch (_: Exception) {
        }
    }

    private fun syncTileUi() {
        val tile = qsTile ?: return
        val active = KeepAliveService.isRunning
        val paused = KeepAliveService.currentSnapshot?.pausedForBattery == true

        tile.state = if (active) Tile.STATE_ACTIVE else Tile.STATE_INACTIVE
        tile.label = "AI 常驻保活"
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            tile.subtitle = when {
                !active -> "已关闭"
                paused -> "未插电暂停"
                else -> "运行中"
            }
        }
        tile.updateTile()
    }

    companion object {
        fun requestTileSync(context: Context) {
            try {
                requestListeningState(context, ComponentName(context, KeepAliveTileService::class.java))
            } catch (_: Exception) {
            }
        }
    }
}
