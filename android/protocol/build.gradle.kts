plugins {
  alias(libs.plugins.kotlin.jvm)
  alias(libs.plugins.kotlin.serialization)
}

kotlin {
  jvmToolchain(17)
}

dependencies {
  api(libs.kotlinx.serialization.json)
  testImplementation(libs.junit)
}

tasks.test {
  // Shared cross-platform vectors live in docs/protocol-vectors.
  systemProperty("weave.vectors", rootProject.file("../docs/protocol-vectors").absolutePath)
}
