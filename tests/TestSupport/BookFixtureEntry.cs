// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.BookFixture;

public static class BookFixtureEntry
{
    public static IEffectReviewProvider Create(bool holdPublication, Action? beforePrepare) =>
        new BookEffectReview { HoldPublication = holdPublication, BeforePrepare = beforePrepare };

    public static (RecordEnvelope? Operation, Problem Problem) Hold(EstateService service, string by, IEffectReviewProvider pack,
        RecordReference charter, string manuscript, EffectReviewExposure? exposure) =>
        BookEffectReview.Hold(service, by, pack.Action, new(charter, manuscript, exposure));
}
