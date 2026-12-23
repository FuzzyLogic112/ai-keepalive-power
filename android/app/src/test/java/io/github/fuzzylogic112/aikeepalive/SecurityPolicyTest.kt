package io.github.fuzzylogic112.aikeepalive

import io.github.fuzzylogic112.aikeepalive.data.PrefsStore
import io.github.fuzzylogic112.aikeepalive.net.PcApiClient
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class SecurityPolicyTest {

    @Test
    fun allowsTailscaleAndPrivateLanCleartextHosts() {
        val allowed = listOf(
            "localhost",
            "127.0.0.1",
            "::1",
            "[::1]",
            "100.64.0.1",
            "100.88.12.34",
            "100.127.255.254",
            "desktop-pc.tail12345.ts.net",
            "10.0.0.1",
            "172.16.0.1",
            "172.31.255.254",
            "192.168.1.50"
        )
        for (host in allowed) {
            assertTrue("Expected allowed cleartext host: $host", PcApiClient.isCleartextHostAllowed(host))
        }
    }

    @Test
    fun blocksPublicAndBoundaryBypassCleartextHosts() {
        val blocked = listOf(
            "8.8.8.8",
            "1.1.1.1",
            "100.63.255.255",
            "100.128.0.1",
            "172.15.255.255",
            "172.32.0.1",
            "192.169.0.1",
            "example.com",
            "evil.ts.net.attacker.com",
            ".ts.net",
            ""
        )
        for (host in blocked) {
            assertFalse("Expected blocked cleartext host: $host", PcApiClient.isCleartextHostAllowed(host))
        }
    }

    @Test
    fun normalizesEndpointUrlsCleanly() {
        assertEquals("http://100.64.0.1:18765", PrefsStore.normalizeUrl("100.64.0.1:18765/"))
        assertEquals("https://pc.tail123.ts.net", PrefsStore.normalizeUrl("https://pc.tail123.ts.net///"))
    }
}
