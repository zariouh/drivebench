# Production preview variant. Shared by signing and the secret-free regression job.
flags=(-PdrivebenchPhase6=true -PdrivebenchUsbCorrection=true -PdrivebenchInputDiagnostics=true
  -PdrivebenchGyroInput=true -PdrivebenchGravityFeedback=true -PdrivebenchFeedbackPrecision=true
  -PdrivebenchPostureReacquisition=true -PdrivebenchPhase10=true)
