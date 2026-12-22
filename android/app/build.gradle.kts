plugins { id("com.android.application"); id("org.jetbrains.kotlin.android") }
val db11 = providers.gradleProperty("drivebenchDb11").orNull == "true"
val minimalDiagnostics = providers.gradleProperty("drivebenchMinimalDiagnostics").map {
    require(it == "true" || it == "false") { "drivebenchMinimalDiagnostics must be true or false" }
    it.toBoolean()
}.orElse(true).get()
val flightRecorder = providers.gradleProperty("drivebenchFlightRecorder").map {
    require(it == "true" || it == "false") { "drivebenchFlightRecorder must be true or false" }
    it.toBoolean()
}.orElse(false).get()
val wifiLowLatency = providers.gradleProperty("drivebenchWifiLowLatency").map {
    require(it == "true" || it == "false") { "drivebenchWifiLowLatency must be true or false" }
    it.toBoolean()
}.orElse(true).get()
val artEngineering = providers.gradleProperty("drivebenchArtEngineering").map { it == "true" }.orElse(false).get()
val artNonDebuggable = artEngineering && providers.gradleProperty("drivebenchArtNonDebuggable").orNull == "true"
val usbCorrection = providers.gradleProperty("drivebenchUsbCorrection").map { it == "true" }.orElse(false).get()
val inputDiagnostics = providers.gradleProperty("drivebenchInputDiagnostics").orNull == "true"
val gyroInput = providers.gradleProperty("drivebenchGyroInput").orNull == "true"
val gravityFeedback = providers.gradleProperty("drivebenchGravityFeedback").orNull == "true"
val phaseTen = providers.gradleProperty("drivebenchPhase10").orNull == "true"
val postureReacquisition = providers.gradleProperty("drivebenchPostureReacquisition").orNull == "true"
val feedbackPrecision = providers.gradleProperty("drivebenchFeedbackPrecision").orNull == "true"
val phaseSix = providers.gradleProperty("drivebenchPhase6").map { it == "true" }.orElse(false).get()
require(!phaseSix || minimalDiagnostics && !flightRecorder && wifiLowLatency && !artEngineering) {
    "Phase 6 packaging requires minimal diagnostics, Wi-Fi low latency, and the production source sets"
}
require(!phaseTen || postureReacquisition) { "Phase 10 requires the existing signed production configuration" }
require(!postureReacquisition || feedbackPrecision) { "Phase 8B requires the signed Phase 7B.4 configuration" }
require(!feedbackPrecision || gravityFeedback) { "Phase 7B.4 requires the signed gravity feedback configuration" }
require(!gravityFeedback || gyroInput) { "Phase 7B.3 requires the signed gyro input configuration" }
require(!gyroInput || inputDiagnostics) { "Phase 7B.2 requires latency-enabled input diagnostics" }
require(!inputDiagnostics || phaseSix && usbCorrection) { "Input diagnostics uses the signed USB Preview release configuration" }
require(!minimalDiagnostics || !flightRecorder) { "Minimal diagnostics cannot run with the detailed recorder" }
val candidateLabel = if (minimalDiagnostics) "Minimal diagnostics experiment" else if (flightRecorder) "Automatic controls · Full Recorder On" else "Automatic controls"
val sourceRevision = providers.environmentVariable("GITHUB_SHA").orNull
    ?.takeIf { it.matches(Regex("[0-9a-f]{40}")) }.orEmpty()

android {
    namespace = "com.drivebench.controller"
    compileSdk = 35
    defaultConfig {
        applicationId = "com.drivebench.controller"
        minSdk = 26
        targetSdk = 35
        versionCode = if (phaseTen) 105 else if (postureReacquisition) 76 else if (feedbackPrecision) 74 else if (gravityFeedback) 72 else if (gyroInput) 70 else if (inputDiagnostics) 68 else if (usbCorrection) 66 else if (phaseSix) 64 else 63
        versionName = if (phaseTen) "0.3.88-native-interface" else if (postureReacquisition) "0.3.67-posture-reacquisition" else if (feedbackPrecision) "0.3.66-feedback-precision" else if (gravityFeedback) "0.3.65-gravity-feedback" else if (gyroInput) "0.3.64-gyro-input" else if (inputDiagnostics) "0.3.63-input-diagnostics" else if (usbCorrection) "0.3.62-usb" else if (phaseSix) "0.3.61-phase6" else if (minimalDiagnostics) "0.3.60-minimal" else "0.3.60"
        testInstrumentationRunner = if (artEngineering) "com.drivebench.controller.ArtRuntimeTrial"
            else "com.drivebench.controller.ConnectionLifecycleSmoke"
        buildConfigField("String", "SOURCE_REVISION", "\"$sourceRevision\"")
        manifestPlaceholders["flightRecorderEnabled"] = flightRecorder.toString()
        buildConfigField("boolean", "MINIMAL_DIAGNOSTICS", minimalDiagnostics.toString())
        buildConfigField("boolean", "DB11", db11.toString())
        buildConfigField("boolean", "CHANGE_AWARE", "false")
        buildConfigField("boolean", "FLIGHT_RECORDER", flightRecorder.toString())
        buildConfigField("boolean", "HUD_RECORDER", "false")
        buildConfigField("boolean", "WIFI_LOW_LATENCY", wifiLowLatency.toString())
        buildConfigField("boolean", "ART_ENGINEERING", "false")
        buildConfigField("String", "CANDIDATE_LABEL", "\"$candidateLabel\"")
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    buildFeatures { buildConfig = true }
    if (artEngineering) {
        sourceSets.getByName("debug") {
            manifest.srcFile("src/artEngineering/AndroidManifest.xml")
            java.srcDir("src/artEngineering/java")
        }
        sourceSets.getByName("androidTest").java.srcDir("src/artEngineeringTest/java")
        sourceSets.getByName("release").java.srcDir("src/ordinaryArtStub/java")
    } else {
        sourceSets.getByName("main").java.srcDir("src/ordinaryArtStub/java")
    }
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
            isDebuggable = !artNonDebuggable && !db11
            buildConfigField("boolean", "ART_ENGINEERING", artEngineering.toString())
            applicationIdSuffix=".preview"
            buildConfigField("boolean", "HUD_RECORDER", (!minimalDiagnostics).toString())
            manifestPlaceholders["flightRecorderEnabled"] = (!minimalDiagnostics).toString()
            manifestPlaceholders["appLabel"]="DriveBench Preview $candidateLabel"
        }
        getByName("release") { isMinifyEnabled=false }
        if (phaseSix) create("previewRelease") {
            initWith(getByName("release"))
            applicationIdSuffix = ".preview"
            isDebuggable = false
            signingConfig = signingConfigs.getByName("debug")
            manifestPlaceholders["appLabel"] = "DriveBench Preview"
            val label = if (phaseTen) "Driving profiles" else if (postureReacquisition) "Phase 8B · Gyro posture reacquisition" else if (feedbackPrecision) "Phase 7B.4 · Feedback precision" else if (gravityFeedback) "Phase 7B.3 · Gravity steering" else if (gyroInput) "Phase 7B.2 · Gyro input" else if (inputDiagnostics) "Phase 7B.1 · Input diagnostics" else "Phase 6 · Minimal diagnostics"
            val early = db11 && providers.gradleProperty("drivebenchChangeAware").orNull == "true"
            buildConfigField("boolean", "CHANGE_AWARE", early.toString())
            val senderLabel = if (!db11) "" else if (early) " · B change-aware" else " · A fixed"
            buildConfigField("String", "CANDIDATE_LABEL", "\"$label$senderLabel\"")
        }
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

// Opt-in framework dispatch fixture. Ordinary JVM tests and app builds require no Robolectric.
if (providers.gradleProperty("digitalTouchFixture").isPresent) {
    android.testOptions.unitTests.isIncludeAndroidResources = true
    android.sourceSets.getByName("test").java.srcDir("src/digitalTest/java")
    dependencies { testImplementation("org.robolectric:robolectric:4.14.1") }
    tasks.withType<Test>().configureEach {
        systemProperty("robolectric.dependency.repo.url", "https://repo.maven.apache.org/maven2")
    }
}

// DB-44. Full DB-11 preview configurations must use the signed previewRelease variant.
androidComponents.beforeVariants(androidComponents.selector().withBuildType("debug")) {
    if (db11 && phaseSix) it.enable = false
}
