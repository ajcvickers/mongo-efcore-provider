"""Writes BenchmarkSeederAsync.cs: the MongoDB benchmarks' BenchmarkSeeder with its I/O made asynchronous, for providers that refuse
synchronous I/O (Couchbase). Run again whenever BenchmarkSeeder.cs changes:  python gen_async_seeder.py
"""
import io, re

src = io.open('../MongoDB.EntityFrameworkCore.Benchmarks/BenchmarkSeeder.cs', encoding='utf-8-sig').read().replace('\r\n', '\n')
out = src.replace('public static class BenchmarkSeeder', 'public static class BenchmarkSeederAsync')
out = re.sub(r'public static void (\w+)\(', r'public static async Task \1Async(', out)
out = out.replace('ctx.SaveChanges();', 'await ctx.SaveChangesAsync();')
out = out.replace('ctx.Database.EnsureCreated();', 'await ctx.Database.EnsureCreatedAsync();')
assert 'SaveChanges()' not in out and 'EnsureCreated()' not in out
header = ('// Generated from ..\\MongoDB.EntityFrameworkCore.Benchmarks\\BenchmarkSeeder.cs by gen_async_seeder.py: do not edit by hand.\n'
          'using Microsoft.EntityFrameworkCore;\n\n')
io.open('BenchmarkSeederAsync.cs', 'w', encoding='utf-8', newline='\r\n').write(header + out)
print('BenchmarkSeederAsync.cs written')
