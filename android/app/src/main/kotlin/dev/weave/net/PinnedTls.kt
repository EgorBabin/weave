package dev.weave.net

import dev.weave.core.Identity
import dev.weave.protocol.Fingerprint
import java.net.Socket
import java.security.Principal
import java.security.PrivateKey
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLEngine
import javax.net.ssl.X509ExtendedKeyManager
import javax.net.ssl.X509ExtendedTrustManager
import okhttp3.OkHttpClient

/**
 * mutual TLS with certificate pinning (PROTOCOL.md §2):
 * we present our AndroidKeyStore certificate and accept only a server whose fingerprint is pinned.
 */
object PinnedTls {
  private val base: OkHttpClient by lazy {
    OkHttpClient.Builder()
      .connectTimeout(6, TimeUnit.SECONDS)
      .readTimeout(0, TimeUnit.SECONDS)
      .pingInterval(10, TimeUnit.SECONDS) // PC gone (no FIN) → noticed within ~10–20 s
      .build()
  }

  fun client(identity: Identity, pinnedFingerprint: String): OkHttpClient {
    val trust = PinningTrustManager(pinnedFingerprint)
    val context = SSLContext.getInstance("TLS").apply {
      init(arrayOf(KeystoreKeyManager(identity)), arrayOf(trust), null)
    }
    return base.newBuilder()
      .sslSocketFactory(context.socketFactory, trust)
      .hostnameVerifier { _, _ -> true } // identity is proven by the pinned fingerprint instead
      .build()
  }

  private class PinningTrustManager(private val pin: String) : X509ExtendedTrustManager() {
    private fun check(chain: Array<out X509Certificate>?) {
      val leaf = chain?.firstOrNull() ?: throw CertificateException("No server certificate")
      val fp = Fingerprint.of(leaf.encoded)
      if (fp != pin) throw CertificateException("Server fingerprint $fp does not match the paired PC")
    }

    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) = check(chain)
    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?, socket: Socket?) = check(chain)
    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?, engine: SSLEngine?) = check(chain)
    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) = throw CertificateException()
    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?, socket: Socket?) = throw CertificateException()
    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?, engine: SSLEngine?) = throw CertificateException()
    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
  }

  private class KeystoreKeyManager(private val identity: Identity) : X509ExtendedKeyManager() {
    override fun chooseClientAlias(keyType: Array<out String>?, issuers: Array<out Principal>?, socket: Socket?) = ALIAS
    override fun chooseEngineClientAlias(keyType: Array<out String>?, issuers: Array<out Principal>?, engine: SSLEngine?) = ALIAS
    override fun getClientAliases(keyType: String?, issuers: Array<out Principal>?) = arrayOf(ALIAS)
    override fun getCertificateChain(alias: String?): Array<X509Certificate> = arrayOf(identity.certificate)
    override fun getPrivateKey(alias: String?): PrivateKey = identity.privateKey
    override fun getServerAliases(keyType: String?, issuers: Array<out Principal>?): Array<String>? = null
    override fun chooseServerAlias(keyType: String?, issuers: Array<out Principal>?, socket: Socket?): String? = null

    private companion object {
      const val ALIAS = "weave"
    }
  }
}
