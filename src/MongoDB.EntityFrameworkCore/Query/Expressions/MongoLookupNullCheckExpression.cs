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
/// Tests whether the document joined for a reference is present (<c>e.Manager != null</c>) or absent (<c>e.Manager == null</c>),
/// by its <c>$lookup</c> alias field after the <c>$unwind</c>.
/// </summary>
/// <remarks>
/// Not a <see cref="MongoFieldExpression"/>: <see cref="LookupAlias"/> names a synthetic field filled by
/// <c>$lookup</c>+<c>$unwind</c> (<c>preserveNullAndEmptyArrays: true</c>), not a stored property. Renders in both
/// dialects, and its negation is the opposite test. Never inside an array element's scope (<c>$elemMatch</c>), where the alias would
/// name a field of the element: <c>MongoFieldPrefixRewriter</c> declines it.
/// </remarks>
internal sealed class MongoLookupNullCheckExpression(string lookupAlias, bool isNotNull, bool hasKey = true) : MongoExpression
{
    public string LookupAlias { get; } = lookupAlias;

    /// <summary><see langword="true"/> for <c>!= null</c>, <see langword="false"/> for <c>== null</c>.</summary>
    public bool IsNotNull { get; } = isNotNull;

    /// <summary>Whether the document has a key. The documents of a keyless entity, from a view, may have no <c>_id</c>.</summary>
    public bool HasKey { get; } = hasKey;

    /// <inheritdoc />
    public override Type Type => typeof(bool);
}
