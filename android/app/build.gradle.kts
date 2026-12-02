plugins { id("com.android.application"); id("org.jetbrains.kotlin.android") }
val flightRecorder = providers.gradleProperty("drivebenchFlightRecorder").map {
    require(it == "true" || it == "false") { "drivebenchFlightRecorder must be true or false" }
    it.toBoolean()
}.orElse(false).get()
val wifiLowLatency = providers.gradleProperty("drivebenchWifiLowLatency").map {
    require(it == "true" || it == "false") { "drivebenchWifiLowLatency must be true or false" }
    it.toBoolean()
}.orElse(true).get()
val candidateLabel = if (flightRecorder) "Automatic controls · Full Recorder On" else "Automatic controls"
val sourceRevision = providers.environmentVariable("GITHUB_SHA").orNull
    ?.takeIf { it.matches(Regex("[0-9a-f]{40}")) }.orEmpty()

android {
    namespace = "com.drivebench.controller"
    compileSdk = 35
    defaultConfig {
        applicationId = "com.drivebench.controller"
        minSdk = 26
        targetSdk = 35
        versionCode = 59
        versionName = "0.3.56"
        testInstrumentationRunner = "com.drivebench.controller.ConnectionLifecycleSmoke"
        buildConfigField("String", "SOURCE_REVISION", "\"$sourceRevision\"")
        manifestPlaceholders["flightRecorderEnabled"] = flightRecorder.toString()
        buildConfigField("boolean", "FLIGHT_RECORDER", flightRecorder.toString())
        buildConfigField("boolean", "HUD_RECORDER", "false")
        buildConfigField("boolean", "WIFI_LOW_LATENCY", wifiLowLatency.toString())
        buildConfigField("String", "CANDIDATE_LABEL", "\"$candidateLabel\"")
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    buildFeatures { buildConfig = true }
    signingConfigs.getByName("debug") {
        System.getenv("DRIVEBENCH_PREVIEW_KEYSTORE")?.let {
            storeFile = file(it)
            System.getenv("DRIVEBENCH_PREVIEW_STORE_PASSWORD")?.let { value -> storePassword = value }
            System.getenv("DRIVEBENCH_PREVIEW_KEY_ALIAS")?.let { value -> keyAlias = value }
            System.getenv("DRIVEBENCH_PREVIEW_KEY_PASSWORD")?.let { value -> keyPassword = value }
        }
    }
    defaultConfig { manifestPlaceholders["appLabel"]="DriveBench" }
    buildTypes {
        getByName("debug") {
            applicationIdSuffix=".preview"
            buildConfigField("boolean", "HUD_RECORDER", "true")
            manifestPlaceholders["flightRecorderEnabled"] = "true"
            manifestPlaceholders["appLabel"]="DriveBench Preview $candidateLabel"
        }
        getByName("release") { isMinifyEnabled=false }
    }
}
kotlin { jvmToolchain(17) }
dependencies {
    implementation("androidx.activity:activity:1.10.1")
    implementation("androidx.camera:camera-camera2:1.4.2")
    implementation("androidx.camera:camera-lifecycle:1.4.2")
    implementation("androidx.camera:camera-view:1.4.2")
    implementation("com.google.zxing:core:3.5.4")
    testImplementation("junit:junit:4.13.2")
}
