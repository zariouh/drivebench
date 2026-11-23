plugins { id("com.android.application"); id("org.jetbrains.kotlin.android") }
val flightRecorder = providers.gradleProperty("drivebenchFlightRecorder").map {
    require(it == "true" || it == "false") { "drivebenchFlightRecorder must be true or false" }
    it.toBoolean()
}.orElse(false).get()
val candidateLabel = if (flightRecorder) "150 ms Neutral Proof · Full Recorder On" else "150 ms Neutral Proof"

android {
    namespace = "com.drivebench.controller"
    compileSdk = 35
    defaultConfig {
        applicationId = "com.drivebench.controller"
        minSdk = 26
        targetSdk = 35
        versionCode = 50
        versionName = "0.3.47"
        manifestPlaceholders["flightRecorderEnabled"] = flightRecorder.toString()
        buildConfigField("boolean", "FLIGHT_RECORDER", flightRecorder.toString())
        buildConfigField("boolean", "HUD_RECORDER", "false")
        buildConfigField("String", "CANDIDATE_LABEL", "\"$candidateLabel\"")
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    buildFeatures { buildConfig = true }
    signingConfigs.getByName("debug") {
        System.getenv("DRIVEBENCH_PREVIEW_KEYSTORE")?.let { storeFile=file(it) }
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
