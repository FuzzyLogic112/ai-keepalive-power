package io.github.fuzzylogic112.aikeepalive.service

import android.content.ComponentName
import android.content.Context
import android.os.Build
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService

class KeepAliveTileService : TileService() {

    override fun onStartListening() {
        super.onStartListening()
        syncTileUi()
    }

    override fun onClick() {
        super.onClick()
        if (KeepAliveService.isRunning) {
            KeepAliveService.stop(this)
        } else {
            KeepAliveService.start(this)
        }
        syncTileUi()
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
