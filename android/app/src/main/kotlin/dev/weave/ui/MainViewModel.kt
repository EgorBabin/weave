package dev.weave.ui

import android.app.Application
import android.content.Context
import android.net.Uri
import androidx.core.content.edit
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import dev.weave.R
import dev.weave.WeaveApp
import dev.weave.core.Setup
import dev.weave.core.SetupState
import dev.weave.feature.PcTimer
import dev.weave.feature.Transfer
import dev.weave.net.ConnState
import dev.weave.net.Pairer
import dev.weave.net.PcConnection
import dev.weave.net.PcStatus
import dev.weave.protocol.MonitorInfo
import dev.weave.protocol.PairingUri
import dev.weave.service.WeaveService
import java.io.File
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch

sealed interface PairingUi {
  data object None : PairingUi
  data class InProgress(val pcName: String) : PairingUi
  data class Success(val pcName: String) : PairingUi
  data class Error(val kind: Kind, val detail: String = "") : PairingUi

  enum class Kind { Invalid, Unreachable, Expired, BadProof, Generic }
}

/** One-shot UI events. */
sealed interface UiEvent {
  data class Message(val res: Int) : UiEvent
  data class OpenScreenshot(val file: File) : UiEvent
  data object OpenDndAccess : UiEvent
}

sealed interface MonitorsUi {
  data object Hidden : MonitorsUi
  data object Loading : MonitorsUi
  data class Ready(val monitors: List<MonitorInfo>) : MonitorsUi
  data object Capturing : MonitorsUi
}

class MainViewModel(application: Application) : AndroidViewModel(application) {
  private val weave = application as WeaveApp
  private val prefs = application.getSharedPreferences("ui", Context.MODE_PRIVATE)

  val pcs: StateFlow<List<PcStatus>> =
    combine(weave.store.pcs, weave.connections.statuses) { pcs, statuses ->
      pcs.map { pc -> PcStatus(pc, statuses.firstOrNull { it.pc.id == pc.id }?.state ?: ConnState.Idle) }
    }.stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), emptyList())

  private val _primaryId = MutableStateFlow(prefs.getString("primaryPc", null))

  /** The PC shown in the hero; falls back to the first paired PC. */
  val primary: StateFlow<PcStatus?> =
    combine(pcs, _primaryId) { list, id -> list.firstOrNull { it.pc.id == id } ?: list.firstOrNull() }
      .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), null)

  val timer: StateFlow<PcTimer?> =
    combine(weave.control.timers, primary) { timers, p -> p?.let { timers[it.pc.id] } }
      .stateIn(viewModelScope, SharingStarted.WhileSubscribed(5_000), null)

  val focusOn: StateFlow<Boolean> = weave.focus.dnd
  val transfers: StateFlow<List<Transfer>> = weave.files.transfers

  private val _setup = MutableStateFlow(Setup.check(application, weave.freezeWatch.frozenRecently.value))
  val setup: StateFlow<SetupState> = _setup.asStateFlow()

  private val _pairing = MutableStateFlow<PairingUi>(PairingUi.None)
  val pairing: StateFlow<PairingUi> = _pairing.asStateFlow()

  private val _monitors = MutableStateFlow<MonitorsUi>(MonitorsUi.Hidden)
  val monitors: StateFlow<MonitorsUi> = _monitors.asStateFlow()

  private val _remoteTargets = MutableStateFlow<RemoteTargetsUi>(RemoteTargetsUi.Hidden)
  val remoteTargets: StateFlow<RemoteTargetsUi> = _remoteTargets.asStateFlow()

  private val _events = MutableSharedFlow<UiEvent>(extraBufferCapacity = 8)
  val events: SharedFlow<UiEvent> = _events

  val phoneName: String get() = weave.identity.deviceName
  val phoneFingerprint: String get() = weave.identity.fingerprint

  init {
    viewModelScope.launch { weave.freezeWatch.frozenRecently.collect { refreshSetup() } }
  }

  fun ensureServiceRunning() {
    if (weave.store.pcs.value.isNotEmpty()) WeaveService.start(weave)
  }

  fun refreshSetup() {
    _setup.value = Setup.check(weave, weave.freezeWatch.frozenRecently.value)
  }

  fun selectPrimary(pcId: String) {
    prefs.edit { putString("primaryPc", pcId) }
    _primaryId.value = pcId
  }

  // ---------- Quick actions ----------

  private fun pc(): PcConnection? = weave.connections.target(primary.value?.pc?.id).also {
    if (it == null) message(R.string.share_no_pc)
  }

  fun toggleFocus() {
    if (!weave.focus.setDnd(!focusOn.value)) _events.tryEmit(UiEvent.OpenDndAccess)
  }

  /** Must be called from a click: Android only lets the focused app read the clipboard. */
  fun sendClipboard() = viewModelScope.launch {
    message(clipboardMessage(weave.clipboard.sendCurrent(primary.value?.pc?.id)))
  }

  fun sendFiles(uris: List<Uri>) {
    if (uris.isEmpty()) return
    val conn = pc() ?: return
    weave.files.send(conn, uris)
  }

  fun cancelTransfer(id: String) = weave.files.cancel(id)

  fun lockPc() {
    val conn = pc() ?: return
    if (weave.control.power(conn, "lock")) message(R.string.pc_locked)
  }

  fun power(action: String) {
    val conn = pc() ?: return
    weave.control.power(conn, action)
  }

  fun setTimer(action: String, minutes: Int) {
    val conn = pc() ?: return
    weave.control.setTimer(conn, action, System.currentTimeMillis() + minutes * 60_000L)
  }

  fun cancelTimer() {
    val conn = pc() ?: return
    weave.control.cancelTimer(conn)
  }

  fun openScreenshotPicker() = viewModelScope.launch {
    val conn = pc() ?: return@launch
    _monitors.value = MonitorsUi.Loading
    _monitors.value = runCatching { weave.control.monitors(conn) }
      .map { MonitorsUi.Ready(it) }
      .getOrElse { message(R.string.screenshot_failed); MonitorsUi.Hidden }
  }

  fun closeScreenshotPicker() {
    _monitors.value = MonitorsUi.Hidden
  }

  fun screenshot(monitorId: String) = viewModelScope.launch {
    val conn = pc() ?: return@launch
    _monitors.value = MonitorsUi.Capturing
    runCatching { weave.control.screenshot(conn, monitorId) }
      .onSuccess { _events.tryEmit(UiEvent.OpenScreenshot(it)) }
      .onFailure { message(R.string.screenshot_failed) }
    _monitors.value = MonitorsUi.Hidden
  }

  fun openRemotePicker() = viewModelScope.launch {
    val conn = pc() ?: return@launch
    _remoteTargets.value = RemoteTargetsUi.Loading
    _remoteTargets.value = runCatching { weave.remote.targets(conn) }
      .map { RemoteTargetsUi.Ready(it.windows.orEmpty(), it.monitors.orEmpty()) }
      .getOrElse { message(R.string.remote_failed); RemoteTargetsUi.Hidden }
  }

  fun closeRemotePicker() {
    _remoteTargets.value = RemoteTargetsUi.Hidden
  }

  private fun message(res: Int) = _events.tryEmit(UiEvent.Message(res))

  // ---------- Pairing & PC management ----------

  fun onScanned(text: String?) {
    if (text == null) return
    val uri = runCatching { PairingUri.parse(text.trim()) }.getOrElse {
      _pairing.value = PairingUi.Error(PairingUi.Kind.Invalid)
      return
    }
    _pairing.value = PairingUi.InProgress(uri.name)
    viewModelScope.launch {
      _pairing.value = try {
        val pc = weave.pairer.pair(uri)
        selectPrimary(pc.id)
        WeaveService.start(weave)
        PairingUi.Success(pc.name)
      } catch (e: Pairer.Failure.Unreachable) {
        PairingUi.Error(PairingUi.Kind.Unreachable, e.tried.joinToString())
      } catch (e: Pairer.Failure.Rejected) {
        when (e.reason) {
          "expired", "no_session" -> PairingUi.Error(PairingUi.Kind.Expired)
          "bad_proof" -> PairingUi.Error(PairingUi.Kind.BadProof)
          else -> PairingUi.Error(PairingUi.Kind.Generic, e.reason)
        }
      } catch (e: Exception) {
        PairingUi.Error(PairingUi.Kind.Generic, e.message ?: e.javaClass.simpleName)
      }
    }
  }

  fun dismissPairing() {
    _pairing.value = PairingUi.None
  }

  fun unpair(pcId: String) = weave.connections.unpair(pcId)

  fun setManualHost(pcId: String, host: String) {
    weave.store.update(pcId) { it.copy(manualHost = host.trim().ifEmpty { null }) }
  }

  fun reconnect() = WeaveService.start(weave, WeaveService.ACTION_RECONNECT)
}
