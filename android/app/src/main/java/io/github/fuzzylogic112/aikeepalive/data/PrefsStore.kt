package io.github.fuzzylogic112.aikeepalive.data

import android.content.Context
import android.net.Uri
import org.json.JSONArray
import org.json.JSONObject
import java.util.UUID

data class PcNode(
    val id: String,
    val name: String,
    val baseUrl: String,
    val token: String
)

class PrefsStore(context: Context) {
    private val prefs = context.getSharedPreferences("ai_keepalive_prefs", Context.MODE_PRIVATE)

    var keepWifiLock: Boolean
        get() = prefs.getBoolean("keep_wifi_lock", true)
        set(value) = prefs.edit().putBoolean("keep_wifi_lock", value).apply()

    var ultraLowLatencyWifi: Boolean
        get() = prefs.getBoolean("ultra_low_latency_wifi", false)
        set(value) = prefs.edit().putBoolean("ultra_low_latency_wifi", value).apply()

    var autoStartOnBoot: Boolean
        get() = prefs.getBoolean("auto_start_on_boot", false)
        set(value) = prefs.edit().putBoolean("auto_start_on_boot", value).apply()

    var serviceDesiredActive: Boolean
        get() = prefs.getBoolean("service_desired_active", false)
        set(value) = prefs.edit().putBoolean("service_desired_active", value).apply()

    var selectedNodeId: String?
        get() = prefs.getString("selected_node_id", null)
        set(value) = prefs.edit().putString("selected_node_id", value).apply()

    fun getNodes(): MutableList<PcNode> {
        val raw = prefs.getString("pc_nodes_json", "[]") ?: "[]"
        val list = mutableListOf<PcNode>()
        var needsMigration = false
        try {
            val arr = JSONArray(raw)
            for (i in 0 until arr.length()) {
                val obj = arr.optJSONObject(i) ?: continue
                val id = obj.optString("id", "").ifEmpty { UUID.randomUUID().toString() }
                val name = obj.optString("name", "Windows 电脑")
                val url = obj.optString("baseUrl", "")
                val rawToken = obj.optString("token", "")
                if (rawToken.isNotEmpty() && !rawToken.startsWith("enc:v1:")) {
                    needsMigration = true
                }
                val token = TokenCrypto.decrypt(rawToken)
                if (url.isNotBlank()) {
                    list.add(PcNode(id, name, url, token))
                }
            }
            if (needsMigration && list.isNotEmpty()) {
                saveNodes(list)
            }
        } catch (_: Exception) {
        }
        return list
    }

    fun saveNodes(nodes: List<PcNode>) {
        val arr = JSONArray()
        for (n in nodes) {
            val obj = JSONObject()
            obj.put("id", n.id)
            obj.put("name", n.name)
            obj.put("baseUrl", n.baseUrl.trimEnd('/'))
            obj.put("token", TokenCrypto.encrypt(n.token))
            arr.put(obj)
        }
        prefs.edit().putString("pc_nodes_json", arr.toString()).apply()
    }

    fun upsertNode(name: String, rawUrl: String, token: String): PcNode {
        val normalizedUrl = normalizeUrl(rawUrl)
        val nodes = getNodes()
        val existingIdx = nodes.indexOfFirst { it.baseUrl.equals(normalizedUrl, ignoreCase = true) }
        val node = PcNode(
            id = if (existingIdx >= 0) nodes[existingIdx].id else UUID.randomUUID().toString(),
            name = name.ifBlank { "Windows 节点" },
            baseUrl = normalizedUrl,
            token = token.trim()
        )
        if (existingIdx >= 0) {
            nodes[existingIdx] = node
        } else {
            nodes.add(node)
        }
        saveNodes(nodes)
        selectedNodeId = node.id
        return node
    }

    fun deleteNode(id: String) {
        val nodes = getNodes().filterNot { it.id == id }
        saveNodes(nodes)
        if (selectedNodeId == id) {
            selectedNodeId = nodes.firstOrNull()?.id
        }
    }

    companion object {
        fun normalizeUrl(raw: String): String {
            var u = raw.trim().trimEnd('/')
            if (!u.startsWith("http://", ignoreCase = true) &&
                !u.startsWith("https://", ignoreCase = true)
            ) {
                u = "http://$u"
            }
            return u
        }

        fun parsePairUri(text: String): Triple<String, String, String>? {
            val trimmed = text.trim()
            val idx = trimmed.indexOf("aikeepalive://pair", ignoreCase = true)
            if (idx < 0) return null
            val candidate = trimmed.substring(idx).split(Regex("\\s+")).firstOrNull() ?: return null
            return try {
                val uri = Uri.parse(candidate)
                val url = uri.getQueryParameter("url")?.trim().orEmpty()
                val token = uri.getQueryParameter("token")?.trim().orEmpty()
                val name = uri.getQueryParameter("name")?.trim().orEmpty().ifBlank { "Windows 电脑" }
                if (url.isBlank() || token.isBlank()) null else Triple(name, url, token)
            } catch (_: Exception) {
                null
            }
        }
    }
}
