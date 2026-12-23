package io.github.fuzzylogic112.aikeepalive.net

import io.github.fuzzylogic112.aikeepalive.data.PcNode
import org.json.JSONObject
import java.io.BufferedReader
import java.io.InputStreamReader
import java.net.HttpURLConnection
import java.net.URL

data class PcRemoteStatus(
    val hostName: String,
    val activeSchemeName: String,
    val isAiActive: Boolean,
    val previousSchemeName: String,
    val onAc: Boolean,
    val batteryPercent: Int,
    val tailscaleIp: String,
    val lanIp: String,
    val standbyAc: String,
    val standbyDc: String,
    val videoAc: String,
    val conLockAc: String,
    val lidAc: String,
    val lidDc: String,
    val wlanAc: String,
    val cpuAc: String,
    val events: List<String>,
    val latencyMs: Long
)

sealed class ApiResult {
    data class Success(val status: PcRemoteStatus) : ApiResult()
    data class Error(val message: String) : ApiResult()
}

object PcApiClient {
    fun fetchStatus(node: PcNode): ApiResult = call(node, "GET", "/api/status")
    fun enableAi(node: PcNode): ApiResult = call(node, "POST", "/api/enable")
    fun restoreDaily(node: PcNode): ApiResult = call(node, "POST", "/api/restore")

    private fun call(node: PcNode, method: String, path: String): ApiResult {
        val startMs = System.currentTimeMillis()
        var conn: HttpURLConnection? = null
        return try {
            val url = URL(node.baseUrl.trimEnd('/') + path)
            conn = (url.openConnection() as HttpURLConnection).apply {
                requestMethod = method
                connectTimeout = 5000
                readTimeout = 8000
                useCaches = false
                setRequestProperty("Authorization", "Bearer ${node.token}")
                setRequestProperty("Accept", "application/json")
                if (method == "POST") {
                    doOutput = true
                    setFixedLengthStreamingMode(0)
                }
            }

            val code = conn.responseCode
            val stream = if (code in 200..299) conn.inputStream else conn.errorStream
            val body = if (stream != null) {
                BufferedReader(InputStreamReader(stream, Charsets.UTF_8)).use { it.readText() }
            } else {
                ""
            }

            val latency = (System.currentTimeMillis() - startMs).coerceAtLeast(1L)
            if (code == 401) {
                return ApiResult.Error("鉴权失败（HTTP 401）：请检查访问 Token 是否与电脑托盘一致")
            }
            if (code !in 200..299) {
                return ApiResult.Error("电脑返回错误（HTTP $code）：$body")
            }

            val json = JSONObject(body)
            val s = json.optJSONObject("settings") ?: JSONObject()
            val evArr = json.optJSONArray("events")
            val events = mutableListOf<String>()
            if (evArr != null) {
                for (i in 0 until evArr.length()) {
                    events.add(evArr.optString(i, ""))
                }
            }

            ApiResult.Success(
                PcRemoteStatus(
                    hostName = json.optString("hostName", node.name),
                    activeSchemeName = json.optString("activeSchemeName", "未知"),
                    isAiActive = json.optBoolean("isAiActive", false),
                    previousSchemeName = json.optString("previousSchemeName", "日常模式"),
                    onAc = json.optBoolean("onAc", true),
                    batteryPercent = json.optInt("batteryPercent", 100),
                    tailscaleIp = json.optString("tailscaleIp", ""),
                    lanIp = json.optString("lanIp", ""),
                    standbyAc = s.optString("standbyAc", "-"),
                    standbyDc = s.optString("standbyDc", "-"),
                    videoAc = s.optString("videoAc", "-"),
                    conLockAc = s.optString("conLockAc", "-"),
                    lidAc = s.optString("lidAc", "-"),
                    lidDc = s.optString("lidDc", "-"),
                    wlanAc = s.optString("wlanAc", "-"),
                    cpuAc = s.optString("cpuAc", "-"),
                    events = events,
                    latencyMs = latency
                )
            )
        } catch (e: Exception) {
            ApiResult.Error("无法连接到 ${node.baseUrl}\n原因：${e.message ?: e.javaClass.simpleName}\n请确认：1) 电脑托盘已开启「手机远程控制」；2) 双方已连同一 Wi-Fi 或均已在线 Tailscale。")
        } finally {
            conn?.disconnect()
        }
    }
}
