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

    /**
     * Application-layer transport guard:
     * HTTPS is allowed for any host; cleartext HTTP is ONLY allowed for localhost,
     * Tailscale CGNAT (100.64.0.0/10), Tailscale MagicDNS (*.ts.net), or RFC1918 LAN IPs.
     */
    internal fun isCleartextHostAllowed(host: String): Boolean {
        val h = host.trim().lowercase().trim('[', ']')
        if (h == "localhost" || h == "127.0.0.1" || h == "::1") return true
        if (h.endsWith(".ts.net") && h.length > 7 &&
            Regex("^[a-z0-9]([a-z0-9-]*[a-z0-9])?(\\.[a-z0-9]([a-z0-9-]*[a-z0-9])?)*\\.ts\\.net$").matches(h)
        ) {
            return true
        }
        val parts = h.split(".")
        if (parts.size != 4) return false
        val octets = parts.map { it.toIntOrNull() ?: return false }
        if (octets.any { it !in 0..255 }) return false
        val (a, b) = octets[0] to octets[1]
        if (a == 100 && b in 64..127) return true // Tailscale CGNAT (WireGuard encrypted)
        if (a == 10) return true                  // RFC1918 10.0.0.0/8
        if (a == 172 && b in 16..31) return true  // RFC1918 172.16.0.0/12
        if (a == 192 && b == 168) return true     // RFC1918 192.168.0.0/16
        return false
    }

    private const val MAX_RESPONSE_BYTES = 65536

    private fun readBoundedUtf8(stream: java.io.InputStream): String {
        val buf = ByteArray(4096)
        val out = java.io.ByteArrayOutputStream()
        var total = 0
        while (total < MAX_RESPONSE_BYTES) {
            val n = stream.read(buf, 0, minOf(buf.size, MAX_RESPONSE_BYTES - total))
            if (n <= 0) break
            out.write(buf, 0, n)
            total += n
        }
        return String(out.toByteArray(), Charsets.UTF_8)
    }

    private fun call(node: PcNode, method: String, path: String): ApiResult {
        val startMs = System.currentTimeMillis()
        var conn: HttpURLConnection? = null
        return try {
            val url = URL(node.baseUrl.trimEnd('/') + path)
            val proto = url.protocol.lowercase()
            if (proto != "https" && proto != "http") {
                return ApiResult.Error("不支持的协议：$proto，仅支持 https 或私网 http")
            }
            if (proto == "http" && !isCleartextHostAllowed(url.host)) {
                return ApiResult.Error(
                    "安全拦截：禁止通过明文 HTTP 向公网主机（${url.host}）发送访问 Token。\n请改用 Tailscale 地址（100.x.y.z / *.ts.net）、局域网地址或 HTTPS。"
                )
            }

            conn = (url.openConnection() as HttpURLConnection).apply {
                requestMethod = method
                connectTimeout = 5000
                readTimeout = 8000
                useCaches = false
                instanceFollowRedirects = false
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
                stream.use { readBoundedUtf8(it) }
            } else {
                ""
            }

            val latency = (System.currentTimeMillis() - startMs).coerceAtLeast(1L)
            if (code == 401) {
                return ApiResult.Error("鉴权失败（HTTP 401）：请检查访问 Token 是否与电脑托盘一致")
            }
            if (code == 403) {
                return ApiResult.Error("电脑拒绝访问（HTTP 403）：请确认电脑端访问范围设置（如开启了仅限 Tailscale）")
            }
            if (code == 429) {
                return ApiResult.Error("请求过于频繁（HTTP 429），请稍后重试")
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
