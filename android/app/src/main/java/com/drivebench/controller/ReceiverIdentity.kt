package com.drivebench.controller

import java.security.GeneralSecurityException
import java.security.cert.CertificateException
import java.security.cert.CertificateFactory
import java.security.cert.X509Certificate

internal object ReceiverIdentity {
    private const val PREFIX = "urn:drivebench:anchor:"

    fun verify(leaf: X509Certificate, pin: String) {
        leaf.checkValidity()
        if (LanWire.certificateMatches(leaf.encoded, pin)) return

        // The original DER is pinned data, never an alternate live leaf.
        // Only the same key may sign and terminate TLS for this installation.
        try {
            val name = leaf.subjectAlternativeNames?.singleOrNull()
            val uri = name?.getOrNull(1) as? String
            if (name?.firstOrNull() != 6 || uri == null || !uri.startsWith(PREFIX)) reject()
            val hex = uri.substring(PREFIX.length)
            if (hex.length !in 2..8192 || hex.length % 2 != 0) reject()
            val der = ByteArray(hex.length / 2) { i ->
                hex.substring(i * 2, i * 2 + 2).toIntOrNull(16)?.toByte() ?: reject()
            }
            if (!LanWire.certificateMatches(der, pin)) reject()
            val anchor = CertificateFactory.getInstance("X.509")
                .generateCertificate(der.inputStream()) as X509Certificate
            if (!anchor.publicKey.encoded.contentEquals(leaf.publicKey.encoded)) reject()
            leaf.verify(anchor.publicKey)
        } catch (failure: GeneralSecurityException) {
            throw CertificateException("Receiver identity could not be verified", failure)
        }
    }

    private fun reject(): Nothing = throw CertificateException("Receiver identity changed")
}
