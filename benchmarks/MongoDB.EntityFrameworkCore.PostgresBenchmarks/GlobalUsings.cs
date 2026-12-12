// The linked model files declare their keys as BenchmarkKey. int is a native key type on both databases, so neither pays for a value
// converter, and both hold the same key values.
global using BenchmarkKey = System.Int32;
