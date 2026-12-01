# kotlinx.serialization: keep generated serializers for protocol messages.
-keepattributes *Annotation*, InnerClasses
-keepclassmembers class dev.weave.** {
    *** Companion;
}
-keepclasseswithmembers class dev.weave.** {
    kotlinx.serialization.KSerializer serializer(...);
}
-keep,includedescriptorclasses class dev.weave.**$$serializer { *; }

# OkHttp ships its own rules; silence optional platform warnings.
-dontwarn org.conscrypt.**
-dontwarn org.bouncycastle.**
-dontwarn org.openjsse.**
