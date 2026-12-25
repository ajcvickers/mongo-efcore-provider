/* Copyright 2023-present MongoDB Inc.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 * http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System;

namespace MongoDB.EntityFrameworkCore.Query.Expressions;

/// <summary>
/// The scalar element a predicate or selector over a <see cref="MongoArrayExpression"/> is evaluated for (<c>n</c> in
/// <c>x.Nums.Any(n =&gt; n &gt; 7)</c>).
/// </summary>
internal sealed class MongoCurrentElementExpression : MongoExpression
{
    public MongoCurrentElementExpression(MongoArrayElementInfo element)
    {
        Element = element;
    }

    public MongoArrayElementInfo Element { get; }

    /// <inheritdoc />
    public override Type Type
        => Element.ClrType;
}
