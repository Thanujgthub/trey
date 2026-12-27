# Trey keeps no reflection-based code; defaults are enough for that.

# R8 9.0 breaks synchronized blocks when it inlines them into other methods: Android then rejects the class
# and the app dies at start. Trey's own code stays as it was compiled; the libraries are optimized.
-keep,allowshrinking,allowobfuscation class app.trey.** { *; }
