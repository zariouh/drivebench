package com.drivebench.controller

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.AtomicFile
import java.io.File
import java.io.IOException
import java.security.KeyStore
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey

/** Used only on connection setup and explicit trust changes, never on the input path. */
internal class PairingVault(context: Context) {
    private val file = AtomicFile(File(context.noBackupFilesDir, "trusted-pc-v2.bin"))
    private val alias = "DriveBenchTrustedPcV2"

    private fun key(create: Boolean): SecretKey {
        val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        val existing = store.getKey(alias, null)
        if (existing is SecretKey) return existing
        if (!create) throw IOException("Saved pairing key is unavailable")
        return KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore").apply {
            init(KeyGenParameterSpec.Builder(alias, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setKeySize(256).setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build())
        }.generateKey()
    }

    fun load(): List<TrustedPc> {
        if (!file.baseFile.exists() && !File(file.baseFile.path + ".bak").exists()) return emptyList()
        val encrypted = file.openRead().use { input ->
            val bytes = ByteArray(32769)
            var count = 0
            while (count < bytes.size) {
                val size = input.read(bytes, count, bytes.size - count)
                if (size < 0) break
                count += size
            }
            require(count <= 32768)
            bytes.copyOf(count)
        }
        return SavedPairing.openAll(encrypted, key(false))
    }

    fun save(infos: List<TrustedPc>) {
        val encrypted = SavedPairing.sealAll(infos, key(true))
        val output = file.startWrite()
        try { output.write(encrypted); file.finishWrite(output) }
        catch (error: Exception) { file.failWrite(output); throw error }
    }

    fun forget() {
        file.delete()
        val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        store.deleteEntry(alias)
    }
}
