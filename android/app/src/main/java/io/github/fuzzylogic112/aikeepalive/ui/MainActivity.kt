package io.github.fuzzylogic112.aikeepalive.ui

import android.Manifest
import android.annotation.SuppressLint
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.res.ColorStateList
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.provider.Settings
import android.view.LayoutInflater
import android.view.View
import android.widget.AdapterView
import android.widget.ArrayAdapter
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Spinner
import android.widget.TextView
import android.widget.Toast
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import com.google.android.material.bottomnavigation.BottomNavigationView
import com.google.android.material.button.MaterialButton
import com.google.android.material.materialswitch.MaterialSwitch
import io.github.fuzzylogic112.aikeepalive.R
import io.github.fuzzylogic112.aikeepalive.data.PcNode
import io.github.fuzzylogic112.aikeepalive.data.PrefsStore
import io.github.fuzzylogic112.aikeepalive.net.ApiResult
import io.github.fuzzylogic112.aikeepalive.net.PcApiClient
import io.github.fuzzylogic112.aikeepalive.service.KeepAliveService
import io.github.fuzzylogic112.aikeepalive.service.LocalKeepAliveSnapshot
import java.util.concurrent.Executors

class MainActivity : AppCompatActivity() {

    private lateinit var prefs: PrefsStore
    private val ioExecutor = Executors.newSingleThreadExecutor()

    private lateinit var scrollLocal: ScrollView
    private lateinit var scrollRemote: ScrollView
    private lateinit var bottomNav: BottomNavigationView

    // Tab 1 views
    private lateinit var tvLocalBadge: TextView
    private lateinit var tvLocalPowerInfo: TextView
    private lateinit var tvLocalLockInfo: TextView
    private lateinit var btnToggleLocal: MaterialButton
    private lateinit var swOnlyCharging: MaterialSwitch
    private lateinit var swWifiLock: MaterialSwitch
    private lateinit var swBootAuto: MaterialSwitch
    private lateinit var tvBatteryWhitelistStatus: TextView
    private lateinit var btnBatteryWhitelist: MaterialButton
    private lateinit var btnNotifPerm: MaterialButton

    // Tab 2 views
    private lateinit var spNodes: Spinner
    private lateinit var btnAddNode: MaterialButton
    private lateinit var btnDeleteNode: MaterialButton
    private lateinit var tvRemoteEmptyHint: TextView
    private lateinit var cardRemoteStatus: LinearLayout
    private lateinit var tvPcName: TextView
    private lateinit var tvPcEndpoint: TextView
    private lateinit var tvPcOnlineBadge: TextView
    private lateinit var tvPcSchemeBadge: TextView
    private lateinit var tvPcPowerInfo: TextView
    private lateinit var btnPcEnableAi: MaterialButton
    private lateinit var btnPcRestoreDaily: MaterialButton
    private lateinit var btnPcRefresh: MaterialButton
    private lateinit var tvPcDetails: TextView
    private lateinit var tvPcEvents: TextView

    private var currentNodes: List<PcNode> = emptyList()
    private var suppressSpinnerCallback: Boolean = false

    private val notifPermLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { granted ->
        Toast.makeText(
            this,
            if (granted) "已授予通知权限，保活状态将常驻通知栏" else "未授予通知权限，前台保活通知可能被隐藏",
            Toast.LENGTH_SHORT
        ).show()
    }

    private val localListener: (LocalKeepAliveSnapshot) -> Unit = { snapshot ->
        runOnUiThread { renderLocalSnapshot(snapshot) }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_main)
        prefs = PrefsStore(this)

        bindViews()
        setupLocalTab()
        setupRemoteTab()
        setupBottomNav()
        handleAutoStartIntent(intent)
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        handleAutoStartIntent(intent)
    }

    private fun handleAutoStartIntent(intent: Intent?) {
        if (intent?.getBooleanExtra(EXTRA_AUTO_START_KEEPALIVE, false) == true) {
            intent.removeExtra(EXTRA_AUTO_START_KEEPALIVE)
            if (!KeepAliveService.isRunning) {
                ensureNotificationPermission()
                KeepAliveService.start(this)
            }
        }
    }

    override fun onStart() {
        super.onStart()
        KeepAliveService.addListener(localListener)
        refreshLocalUi()
        refreshComplianceUi()
    }

    override fun onStop() {
        KeepAliveService.removeListener(localListener)
        super.onStop()
    }

    override fun onDestroy() {
        ioExecutor.shutdownNow()
        super.onDestroy()
    }

    private fun bindViews() {
        scrollLocal = findViewById(R.id.scrollLocal)
        scrollRemote = findViewById(R.id.scrollRemote)
        bottomNav = findViewById(R.id.bottomNav)

        tvLocalBadge = findViewById(R.id.tvLocalBadge)
        tvLocalPowerInfo = findViewById(R.id.tvLocalPowerInfo)
        tvLocalLockInfo = findViewById(R.id.tvLocalLockInfo)
        btnToggleLocal = findViewById(R.id.btnToggleLocal)
        swOnlyCharging = findViewById(R.id.swOnlyCharging)
        swWifiLock = findViewById(R.id.swWifiLock)
        swBootAuto = findViewById(R.id.swBootAuto)
        tvBatteryWhitelistStatus = findViewById(R.id.tvBatteryWhitelistStatus)
        btnBatteryWhitelist = findViewById(R.id.btnBatteryWhitelist)
        btnNotifPerm = findViewById(R.id.btnNotifPerm)

        spNodes = findViewById(R.id.spNodes)
        btnAddNode = findViewById(R.id.btnAddNode)
        btnDeleteNode = findViewById(R.id.btnDeleteNode)
        tvRemoteEmptyHint = findViewById(R.id.tvRemoteEmptyHint)
        cardRemoteStatus = findViewById(R.id.cardRemoteStatus)
        tvPcName = findViewById(R.id.tvPcName)
        tvPcEndpoint = findViewById(R.id.tvPcEndpoint)
        tvPcOnlineBadge = findViewById(R.id.tvPcOnlineBadge)
        tvPcSchemeBadge = findViewById(R.id.tvPcSchemeBadge)
        tvPcPowerInfo = findViewById(R.id.tvPcPowerInfo)
        btnPcEnableAi = findViewById(R.id.btnPcEnableAi)
        btnPcRestoreDaily = findViewById(R.id.btnPcRestoreDaily)
        btnPcRefresh = findViewById(R.id.btnPcRefresh)
        tvPcDetails = findViewById(R.id.tvPcDetails)
        tvPcEvents = findViewById(R.id.tvPcEvents)
    }

    private fun setupBottomNav() {
        bottomNav.setOnItemSelectedListener { item ->
            when (item.itemId) {
                R.id.nav_local -> {
                    scrollLocal.visibility = View.VISIBLE
                    scrollRemote.visibility = View.GONE
                    true
                }
                R.id.nav_remote -> {
                    scrollLocal.visibility = View.GONE
                    scrollRemote.visibility = View.VISIBLE
                    reloadNodesSpinner(autoFetch = true)
                    true
                }
                else -> false
            }
        }
    }

    private fun setupLocalTab() {
        swOnlyCharging.isChecked = prefs.onlyWhenCharging
        swWifiLock.isChecked = prefs.keepWifiLock
        swBootAuto.isChecked = prefs.autoStartOnBoot

        swOnlyCharging.setOnCheckedChangeListener { _, isChecked ->
            prefs.onlyWhenCharging = isChecked
            KeepAliveService.refresh(this)
        }
        swWifiLock.setOnCheckedChangeListener { _, isChecked ->
            prefs.keepWifiLock = isChecked
            KeepAliveService.refresh(this)
        }
        swBootAuto.setOnCheckedChangeListener { _, isChecked ->
            prefs.autoStartOnBoot = isChecked
        }

        btnToggleLocal.setOnClickListener {
            if (KeepAliveService.isRunning) {
                KeepAliveService.stop(this)
            } else {
                ensureNotificationPermission()
                KeepAliveService.start(this)
            }
        }

        btnBatteryWhitelist.setOnClickListener {
            requestIgnoreBatteryOptimizations()
        }

        btnNotifPerm.setOnClickListener {
            ensureNotificationPermission(showAlreadyGrantedToast = true)
        }
    }

    private fun refreshLocalUi() {
        val snap = KeepAliveService.currentSnapshot
        if (snap != null && KeepAliveService.isRunning) {
            renderLocalSnapshot(snap)
        } else {
            val (plugged, pct) = KeepAliveService.readBatteryInfo(this)
            renderLocalSnapshot(
                LocalKeepAliveSnapshot(
                    serviceRunning = false,
                    cpuLockHeld = false,
                    wifiLockHeld = false,
                    pluggedIn = plugged,
                    batteryPercent = pct,
                    pausedForBattery = false
                )
            )
        }
    }

    private fun renderLocalSnapshot(s: LocalKeepAliveSnapshot) {
        val emerald = ContextCompat.getColor(this, R.color.emerald)
        val emeraldBright = ContextCompat.getColor(this, R.color.emerald_bright)
        val amber = ContextCompat.getColor(this, R.color.amber)
        val muted = ContextCompat.getColor(this, R.color.text_secondary)
        val slateBtn = ContextCompat.getColor(this, R.color.slate_btn)
        val textPrimary = ContextCompat.getColor(this, R.color.text_primary)

        when {
            !s.serviceRunning -> {
                tvLocalBadge.text = "○ 本机保活未开启"
                tvLocalBadge.setTextColor(muted)
                btnToggleLocal.text = "开启本机 AI 节点保活"
                btnToggleLocal.backgroundTintList = ColorStateList.valueOf(emerald)
                btnToggleLocal.setTextColor(0xFF0A0F16.toInt())
            }
            s.pausedForBattery -> {
                tvLocalBadge.text = "▲ 已拔电暂停保活（插电自动恢复）"
                tvLocalBadge.setTextColor(amber)
                btnToggleLocal.text = "停止保活服务"
                btnToggleLocal.backgroundTintList = ColorStateList.valueOf(slateBtn)
                btnToggleLocal.setTextColor(textPrimary)
            }
            else -> {
                tvLocalBadge.text = "● 本机 AI 节点保活运行中"
                tvLocalBadge.setTextColor(emeraldBright)
                btnToggleLocal.text = "停止保活服务"
                btnToggleLocal.backgroundTintList = ColorStateList.valueOf(slateBtn)
                btnToggleLocal.setTextColor(textPrimary)
            }
        }

        val powerText = if (s.pluggedIn) {
            "当前供电：已插电充电中（电量 ${s.batteryPercent}%）"
        } else {
            "当前供电：使用电池（电量 ${s.batteryPercent}%）"
        }
        tvLocalPowerInfo.text = powerText
        tvLocalLockInfo.text =
            "CPU 唤醒锁：${if (s.cpuLockHeld) "已持有" else "未持有"}  |  Wi-Fi 锁：${if (s.wifiLockHeld) "已持有" else "未持有"}"
    }

    private fun refreshComplianceUi() {
        val pm = getSystemService(Context.POWER_SERVICE) as PowerManager
        val ignoring = pm.isIgnoringBatteryOptimizations(packageName)
        tvBatteryWhitelistStatus.text = if (ignoring) {
            "电池优化状态：已加入系统白名单（抗 Doze 杀后台已就绪）"
        } else {
            "电池优化状态：尚未忽略电池优化（息屏久后可能被系统限制，建议点击下方按钮放行）"
        }
        tvBatteryWhitelistStatus.setTextColor(
            ContextCompat.getColor(this, if (ignoring) R.color.emerald_bright else R.color.amber)
        )
    }

    @SuppressLint("BatteryLife")
    private fun requestIgnoreBatteryOptimizations() {
        val pm = getSystemService(Context.POWER_SERVICE) as PowerManager
        if (pm.isIgnoringBatteryOptimizations(packageName)) {
            Toast.makeText(this, "本应用已在电池优化白名单中", Toast.LENGTH_SHORT).show()
            return
        }
        try {
            val intent = Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS).apply {
                data = Uri.parse("package:$packageName")
            }
            startActivity(intent)
        } catch (_: Exception) {
            try {
                startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS))
            } catch (_: Exception) {
                Toast.makeText(this, "请手动在系统设置 → 应用 → 电池中选择「无限制」", Toast.LENGTH_LONG).show()
            }
        }
    }

    private fun ensureNotificationPermission(showAlreadyGrantedToast: Boolean = false) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) {
            if (showAlreadyGrantedToast) Toast.makeText(this, "当前安卓版本默认支持通知栏常驻", Toast.LENGTH_SHORT).show()
            return
        }
        val granted = ContextCompat.checkSelfPermission(
            this, Manifest.permission.POST_NOTIFICATIONS
        ) == PackageManager.PERMISSION_GRANTED
        if (granted) {
            if (showAlreadyGrantedToast) Toast.makeText(this, "通知权限已开启", Toast.LENGTH_SHORT).show()
        } else {
            notifPermLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
    }

    // ==================== Tab 2: Remote Windows PC ====================

    private fun setupRemoteTab() {
        btnAddNode.setOnClickListener { showAddNodeDialog() }
        btnDeleteNode.setOnClickListener {
            val node = getSelectedNode() ?: return@setOnClickListener
            AlertDialog.Builder(this)
                .setTitle("删除电脑节点")
                .setMessage("确认移除「${node.name}」(${node.baseUrl})？")
                .setPositiveButton("删除") { _, _ ->
                    prefs.deleteNode(node.id)
                    reloadNodesSpinner(autoFetch = true)
                }
                .setNegativeButton("取消", null)
                .show()
        }

        spNodes.onItemSelectedListener = object : AdapterView.OnItemSelectedListener {
            override fun onItemSelected(parent: AdapterView<*>?, view: View?, pos: Int, id: Long) {
                if (suppressSpinnerCallback) {
                    suppressSpinnerCallback = false
                    return
                }
                val node = currentNodes.getOrNull(pos) ?: return
                prefs.selectedNodeId = node.id
                bindNodeHeader(node)
                triggerRemoteAction(node) { PcApiClient.fetchStatus(it) }
            }

            override fun onNothingSelected(parent: AdapterView<*>?) {}
        }

        btnPcRefresh.setOnClickListener {
            val node = getSelectedNode() ?: return@setOnClickListener
            triggerRemoteAction(node) { PcApiClient.fetchStatus(it) }
        }
        btnPcEnableAi.setOnClickListener {
            val node = getSelectedNode() ?: return@setOnClickListener
            triggerRemoteAction(node) { PcApiClient.enableAi(it) }
        }
        btnPcRestoreDaily.setOnClickListener {
            val node = getSelectedNode() ?: return@setOnClickListener
            triggerRemoteAction(node) { PcApiClient.restoreDaily(it) }
        }

        reloadNodesSpinner(autoFetch = false)
    }

    private fun reloadNodesSpinner(autoFetch: Boolean) {
        currentNodes = prefs.getNodes()
        if (currentNodes.isEmpty()) {
            spNodes.adapter = ArrayAdapter(
                this,
                android.R.layout.simple_spinner_dropdown_item,
                listOf("（暂无绑定电脑）")
            )
            btnDeleteNode.isEnabled = false
            tvRemoteEmptyHint.visibility = View.VISIBLE
            cardRemoteStatus.visibility = View.GONE
            return
        }

        btnDeleteNode.isEnabled = true
        tvRemoteEmptyHint.visibility = View.GONE
        cardRemoteStatus.visibility = View.VISIBLE

        val labels = currentNodes.map { "${it.name}  (${it.baseUrl})" }
        suppressSpinnerCallback = true
        spNodes.adapter = ArrayAdapter(this, android.R.layout.simple_spinner_dropdown_item, labels)

        val savedIdx = currentNodes.indexOfFirst { it.id == prefs.selectedNodeId }.takeIf { it >= 0 } ?: 0
        spNodes.setSelection(savedIdx, false)
        val activeNode = currentNodes[savedIdx]
        bindNodeHeader(activeNode)
        if (autoFetch) {
            triggerRemoteAction(activeNode) { PcApiClient.fetchStatus(it) }
        }
    }

    private fun getSelectedNode(): PcNode? {
        if (currentNodes.isEmpty()) return null
        return currentNodes.getOrNull(spNodes.selectedItemPosition) ?: currentNodes.firstOrNull()
    }

    private fun bindNodeHeader(node: PcNode) {
        tvPcName.text = node.name
        tvPcEndpoint.text = node.baseUrl
    }

    private fun showAddNodeDialog() {
        val view = LayoutInflater.from(this).inflate(R.layout.dialog_add_node, null)
        val btnParse = view.findViewById<MaterialButton>(R.id.btnParseClipboard)
        val etName = view.findViewById<EditText>(R.id.etNodeName)
        val etUrl = view.findViewById<EditText>(R.id.etNodeUrl)
        val etToken = view.findViewById<EditText>(R.id.etNodeToken)

        btnParse.setOnClickListener {
            val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
            val clipText = cm.primaryClip?.getItemAt(0)?.coerceToText(this)?.toString().orEmpty()
            val parsed = PrefsStore.parsePairUri(clipText)
            if (parsed != null) {
                etName.setText(parsed.first)
                etUrl.setText(parsed.second)
                etToken.setText(parsed.third)
                Toast.makeText(this, "已自动填入电脑配对信息", Toast.LENGTH_SHORT).show()
            } else {
                Toast.makeText(this, "剪贴板中未检测到 aikeepalive://pair 配对码", Toast.LENGTH_LONG).show()
            }
        }

        AlertDialog.Builder(this)
            .setTitle("绑定 Windows 电脑节点")
            .setView(view)
            .setPositiveButton("保存并连接") { _, _ ->
                val url = etUrl.text.toString().trim()
                val token = etToken.text.toString().trim()
                val name = etName.text.toString().trim().ifBlank { "Windows 电脑" }
                if (url.isBlank() || token.isBlank()) {
                    Toast.makeText(this, "请填写电脑地址和访问 Token", Toast.LENGTH_SHORT).show()
                    return@setPositiveButton
                }
                prefs.upsertNode(name, url, token)
                reloadNodesSpinner(autoFetch = true)
            }
            .setNegativeButton("取消", null)
            .show()
    }

    private fun triggerRemoteAction(node: PcNode, call: (PcNode) -> ApiResult) {
        tvPcOnlineBadge.text = "连接中..."
        tvPcOnlineBadge.setTextColor(ContextCompat.getColor(this, R.color.amber))
        btnPcEnableAi.isEnabled = false
        btnPcRestoreDaily.isEnabled = false
        btnPcRefresh.isEnabled = false

        ioExecutor.execute {
            val res = call(node)
            runOnUiThread {
                btnPcEnableAi.isEnabled = true
                btnPcRestoreDaily.isEnabled = true
                btnPcRefresh.isEnabled = true

                when (res) {
                    is ApiResult.Success -> {
                        val st = res.status
                        tvPcName.text = "${node.name} (${st.hostName})"
                        tvPcOnlineBadge.text = "● 在线 ${st.latencyMs}ms"
                        tvPcOnlineBadge.setTextColor(ContextCompat.getColor(this, R.color.emerald_bright))

                        tvPcSchemeBadge.text = if (st.isAiActive) {
                            "当前电源方案：${st.activeSchemeName}  [已开启常驻]"
                        } else {
                            "当前电源方案：${st.activeSchemeName}  [日常模式]"
                        }
                        tvPcSchemeBadge.setTextColor(
                            ContextCompat.getColor(this, if (st.isAiActive) R.color.emerald_bright else R.color.text_secondary)
                        )

                        tvPcPowerInfo.text = if (st.onAc) {
                            "电脑供电：已插电 AC（电量 ${st.batteryPercent}%）"
                        } else {
                            "电脑供电：使用电池 DC（电量 ${st.batteryPercent}% — 提醒：挂机请插电）"
                        }
                        tvPcPowerInfo.setTextColor(
                            ContextCompat.getColor(this, if (st.onAc) R.color.text_primary else R.color.amber)
                        )

                        val tsInfo = if (st.tailscaleIp.isNotBlank()) st.tailscaleIp else "未检测到"
                        tvPcDetails.text = buildString {
                            appendLine("Tailscale IP ：$tsInfo")
                            appendLine("局域网 IP    ：${st.lanIp.ifBlank { "-" }}")
                            appendLine("空闲睡眠     ：AC ${st.standbyAc}  |  DC ${st.standbyDc}")
                            appendLine("空闲息屏     ：AC ${st.videoAc}  |  锁屏灭屏 ${st.conLockAc}")
                            appendLine("合上盖子     ：AC ${st.lidAc}  |  DC ${st.lidDc}")
                            appendLine("Wi-Fi 节能   ：AC ${st.wlanAc}")
                            append("CPU 调频     ：AC ${st.cpuAc}")
                        }
                        tvPcEvents.text = if (st.events.isNotEmpty()) {
                            st.events.joinToString("\n")
                        } else {
                            "近期无系统待机/睡眠事件。"
                        }
                    }
                    is ApiResult.Error -> {
                        tvPcOnlineBadge.text = "× 离线/连接失败"
                        tvPcOnlineBadge.setTextColor(ContextCompat.getColor(this, R.color.amber))
                        tvPcDetails.text = res.message
                    }
                }
            }
        }
    }

    companion object {
        const val EXTRA_AUTO_START_KEEPALIVE = "extra_auto_start_keepalive"
    }
}
