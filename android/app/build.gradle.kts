plugins { id("com.android.application"); id("org.jetbrains.kotlin.android") }
android {
    namespace = "com.drivebench.controller"
    compileSdk = 35
    defaultConfig {
        applicationId = "com.drivebench.controller"
        minSdk = 26
        targetSdk = 35
        buildConfigField("boolean", "DB11", "false")
        versionCode = 106
        versionName = "0.4.0"
        testInstrumentationRunner = "com.drivebench.controller.ConnectionLifecycleSmoke"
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
            applicationIdSuffix = ".preview"
            manifestPlaceholders["appLabel"] = "DriveBench Preview"
        }
        getByName("release") { isMinifyEnabled = false }
        create("previewRelease") {
            initWith(getByName("release"))
            applicationIdSuffix = ".preview"
            isDebuggable = false
            buildConfigField("boolean", "DB11", "true")
            signingConfig = signingConfigs.getByName("debug")
            manifestPlaceholders["appLabel"] = "DriveBench Preview"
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
