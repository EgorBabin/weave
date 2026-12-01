package dev.weave.core

import android.content.Context
import android.os.Build
import android.provider.Settings
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import androidx.core.content.edit
import dev.weave.protocol.Fingerprint
import java.math.BigInteger
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.PrivateKey
import java.security.cert.X509Certificate
import java.security.spec.ECGenParameterSpec
import java.util.Date
import java.util.UUID
import javax.security.auth.x500.X500Principal

/**
 * This phone's identity: a stable device id and an ECDSA P-256 key in AndroidKeyStore.
 * The key never leaves secure hardware; its self-signed certificate is our TLS client certificate.
 */
class Identity(private val context: Context) {
  private val prefs = context.getSharedPreferences("identity", Context.MODE_PRIVATE)
  private val keyStore = KeyStore.getInstance(KEYSTORE).apply { load(null) }

  val deviceId: String =
    prefs.getString("deviceId", null) ?: UUID.randomUUID().toString().also { prefs.edit { putString("deviceId", it) } }

  val certificate: X509Certificate by lazy {
    ensureKey()
    keyStore.getCertificate(ALIAS) as X509Certificate
  }

  val fingerprint: String by lazy { Fingerprint.of(certificate.encoded) }

  val privateKey: PrivateKey
    get() {
      ensureKey()
      return keyStore.getKey(ALIAS, null) as PrivateKey
    }

  /** User-visible phone name ("Device name" in system settings), falling back to the model. */
  val deviceName: String
    get() = Settings.Global.getString(context.contentResolver, "device_name")?.takeIf { it.isNotBlank() }
      ?: "${Build.MANUFACTURER.replaceFirstChar { it.uppercase() }} ${Build.MODEL}"

  val model: String get() = if (Build.MODEL.startsWith(Build.MANUFACTURER, ignoreCase = true)) Build.MODEL else "${Build.MANUFACTURER} ${Build.MODEL}"

  @Synchronized
  private fun ensureKey() {
    if (keyStore.containsAlias(ALIAS)) return
    val now = System.currentTimeMillis()
    val spec = KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_SIGN or KeyProperties.PURPOSE_VERIFY)
      .setAlgorithmParameterSpec(ECGenParameterSpec("secp256r1"))
      // NONE lets Conscrypt sign pre-hashed TLS transcripts; the others cover TLS 1.2/1.3 schemes.
      .setDigests(KeyProperties.DIGEST_NONE, KeyProperties.DIGEST_SHA256, KeyProperties.DIGEST_SHA384, KeyProperties.DIGEST_SHA512)
      .setCertificateSubject(X500Principal("CN=Weave Android"))
      .setCertificateSerialNumber(BigInteger.valueOf(now))
      .setCertificateNotBefore(Date(now - DAY))
      .setCertificateNotAfter(Date(now + 30 * 365 * DAY))
      .build()
    KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, KEYSTORE).apply { initialize(spec) }.generateKeyPair()
  }

  private companion object {
    const val KEYSTORE = "AndroidKeyStore"
    const val ALIAS = "weave_identity_v1"
    const val DAY = 24L * 60 * 60 * 1000
  }
}
