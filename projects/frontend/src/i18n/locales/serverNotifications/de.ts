// Server notification texts, keyed by the NotificationText key the game API sends.
export default {
  bankNeedsCapital: {
    title: 'Der Bank fehlt das Grundkapital',
    body: '{bank} wurde ohne Grundkapital eröffnet und nimmt deshalb keine neuen Einlagen oder Kredite an, bis Sie es einzahlen. Bestehende Kunden behalten ihr Geld.',
  },
  buildingForeclosed: {
    title: 'Gebäude zwangsverwertet und abgerissen',
    body: "'{building}' wurde nach dem Kreditausfall 3 Spieltage lang nicht verkauft. Die Immobilie wurde abgerissen. Schuldentilgung: {debtPaid} {debtCurrency}. Ausgezahlter Überschuss: {surplus} {currency}.",
  },
  cityUnlocked: {
    title: '🎉 {city} ist jetzt freigeschaltet!',
    body: 'Sie können {company} jetzt nach {city} erweitern.',
  },
  constructionCompleted: {
    title: 'Bau abgeschlossen',
    body: '{building} ist jetzt in Betrieb.',
  },
  dividendReceived: {
    title: 'Dividende ausgezahlt',
    body: '{company} hat {amount} {currency} auf Ihr persönliches Konto gezahlt ({perShare} {currency} je Aktie).',
  },
  dividendReceivedByCompany: {
    title: 'Dividende ausgezahlt',
    body: '{owner} hat {amount} {currency} aus der Dividende von {company} erhalten.',
  },
  dividendRejected: {
    title: 'Dividendenvorschlag abgelehnt',
    body: 'Die Aktionäre haben den Dividendenvorschlag von {company} abgelehnt.',
  },
  dividendPolicyApproved: {
    title: 'Dividendenpolitik genehmigt',
    body: 'Die Dividendenpolitik von {company} wurde auf {percent} % geändert.',
  },
  dividendPolicyExpired: {
    title: 'Abstimmung zur Dividendenpolitik beendet',
    body: 'Der Vorschlag zur Dividendenpolitik von {company} ist ohne Mehrheit abgelaufen.',
  },
  dividendCancelledByMerger: {
    title: 'Dividendenabstimmung abgesagt',
    body: '{company} wurde mit einem anderen Unternehmen verschmolzen, daher wurde die Dividendenabstimmung abgesagt.',
  },
  dividendApproved: {
    title: 'Dividendenvorschlag genehmigt',
    body: 'Der Dividendenvorschlag von {company} wurde genehmigt und in Tick {tick} abgerechnet.',
  },
  dividendOpened: {
    title: 'Neuer Dividendenvorschlag',
    body: '{company} hat eine Dividende von {perShare} {currency} je Aktie vorgeschlagen. Die Abstimmung endet in Tick {tick}.',
  },
  recessionWarning: {
    title: 'Rezessionswarnung',
    body: 'Eine Rezession wird erwartet (verbleibende Ticks: {ticks}). Verringern Sie Risiken und halten Sie Liquidität bereit.',
  },
  commodityShockUp: {
    title: 'Rohstoffschock: {resource}',
    body: 'Die Preise für {resource} steigen wegen Lieferengpässen stark an.',
  },
  commodityShockDown: {
    title: 'Rohstoffschock: {resource}',
    body: 'Die Preise für {resource} sinken wegen eines vorübergehenden Überangebots.',
  },
  contractAwarded: {
    title: 'Regierungsauftrag erteilt',
    body: "Ihr Unternehmen hat '{contract}' zu {price} {currency} je Einheit gewonnen.",
  },
  contractDeadline: {
    title: 'Frist des Regierungsauftrags rückt näher',
    body: "Die Frist für den Auftrag '{contract}' endet in Tick {tick}.",
  },
  loanPaymentMissed: {
    title: 'Kreditrate versäumt',
    body: 'Sie haben bei {bank} eine Rate versäumt. Überfällig: {amount} {currency}. Ohne Ausgleich wird das Gebäude {building} gepfändet (verbleibende Ticks: {ticks}).',
  },
  loanDefault: {
    title: 'Kreditausfall',
    body: '{company} ist mit dem Kredit bei {bank} ausgefallen. Die Sicherheit {building} wird zwangsverwertet.',
  },
  productionHaltedInputs: {
    title: 'Produktion angehalten',
    body: '{building} kann {product} nicht herstellen, weil Vorprodukte fehlen.',
  },
  productionHaltedPower: {
    title: 'Produktion angehalten',
    body: '{building} steht still, weil im Netz kein Strom mehr dafür übrig ist. Bauen Sie die Stromerzeugung aus.',
  },
  mineLowReserve: {
    title: 'Vorratswarnung Mine: {resource}',
    body: 'In Ihrer Mine {building} sind weniger als 20 % der Lagerstätte übrig. Rest: {percent} %.\nPlanen Sie bald Ersatzgrundstücke ein.',
  },
  mineDepleting: {
    title: 'Mine erschöpft sich: {resource}',
    body: 'Die Vorräte Ihrer Mine {building} sind unter 15 % gefallen ({percent} % übrig).',
  },
  mineCritical: {
    title: 'Kritischer Vorrat: {resource}',
    body: 'In Ihrer Mine {building} sind weniger als 5 % der Lagerstätte übrig. Rest: {percent} %.\nDie Fördereffizienz ist stark gesunken.',
  },
  mineDepleted: {
    title: 'Mine erschöpft: {resource}',
    body: 'Das Vorkommen {resource} in {building} ist vollständig abgebaut. Kaufen Sie ein neues Abbaugrundstück, um weiter zu produzieren.',
  },
  lowBalance: {
    title: 'Niedriger Kontostand',
    body: 'Konto {account} ist auf {balance} {currency} gefallen (Schwelle {threshold} {currency}).',
  },
  lowInventory: {
    title: 'Niedriger Verkaufsbestand',
    body: '{building} hat nur noch {quantity} Einheiten im Verkaufslager (Schwelle {threshold}).',
  },
  loanDueSoon: {
    title: 'Kreditrate bald fällig',
    body: 'Für {company} steht eine Rate an (verbleibende Ticks: {ticks}).',
  },
  priceSpike: {
    title: 'Preissprung am Markt',
    body: 'Der Verkaufspreis von {product} in {city} ist im letzten Tick um mehr als 30 % gestiegen.',
  },
  oversupply: {
    title: 'Überangebotswarnung',
    body: 'Die Nachfragedeckung für {product} in {city} ist unter 30 % gefallen.',
  },
  b2bSale: {
    title: 'B2B-Verkauf ausgeführt',
    body: '{buyer} hat {quantity} × {item} aus {building} gekauft.',
  },
  mineReplenished: {
    title: 'Mine aufgefüllt: {resource}',
    body: 'In {lot} ({city}) wurde ein weiteres Vorkommen von {resource} entdeckt. {amount} Tonnen können jetzt abgebaut werden.',
  },
  firstDeliverySeller: {
    title: 'Erste Vertragslieferung abgeschlossen',
    body: '{buyer} hat die erste planmäßige Lieferung erhalten.',
  },
  firstDeliveryBuyer: {
    title: 'Erste Vertragslieferung abgeschlossen',
    body: '{seller} hat die erste planmäßige Lieferung zugestellt.',
  },
  contractFulfilled: {
    title: 'Liefervertrag erfüllt',
    body: 'Ein Liefervertrag hat seinen letzten Liefertick erreicht.',
  },
  penaltyPaid: {
    title: 'Vertragsstrafe verhängt',
    body: 'Strafe wegen Unterlieferung: {amount} {currency}.',
  },
  penaltyReceived: {
    title: 'Vertragsstrafe verhängt',
    body: 'Gutschrift aus Vertragsstrafe erhalten: {amount} {currency}.',
  },
  contractWaitingFunds: {
    title: 'Liefervertrag wartet',
    body: '{buyer} kann eine volle Lieferung von {seller} in {currency} nicht bezahlen. Bis sich das ändert, wird nichts geliefert und die Vertragslaufzeit zählt nicht herunter.',
  },
  contractWaitingUnit: {
    title: 'Liefervertrag wartet',
    body: '{buyer} hat keine Einkaufseinheit für die Lieferung von {seller}. Bis sich das ändert, wird nichts geliefert und die Vertragslaufzeit zählt nicht herunter.',
  },
  contractSourceGone: {
    title: 'Liefervertrag beendet',
    body: 'Das Gebäude, aus dem {seller} an {buyer} geliefert hat, steht nicht mehr. Der Vertrag endete ohne Strafe.',
  },
  shipmentSent: {
    title: 'Lieferung angekommen',
    body: 'Lieferung in {destination} angekommen: {quantity} × {item} aus {source}.',
  },
  shipmentDelivered: {
    title: 'Lieferung angekommen',
    body: '{seller} hat {quantity} × {item} nach {destination} geliefert.',
  },
  logisticsCost: {
    title: 'Warnung zu Logistikkosten',
    body: 'Die Versandkosten erreichten {percent} % des Verkaufspreises bei der Lieferung nach {destination}.',
  },
  governmentContractCompleted: {
    title: 'Regierungsauftrag abgeschlossen',
    body: "Der Auftrag '{contract}' wurde erfüllt. Gutgeschriebener Erlös: {revenue} {currency}.",
  },
  buildingDestroyed: {
    title: 'Gebäude abgerissen',
    body: "'{building}' wurde abgerissen. {refund} {currency} wurden Ihrem Konto gutgeschrieben.",
  },
  takeover: {
    title: 'Übernahmewarnung',
    body: '{player} hält jetzt {percent} % an {company}.',
  },
  supplyProposed: {
    title: 'Liefervertrag vorgeschlagen',
    body: '{seller} hat einen langfristigen Liefervertrag vorgeschlagen.',
  },
  supplyCounter: {
    title: 'Gegenvorschlag zum Liefervertrag',
    body: 'Zu Ihrem Liefervertrag wurde ein Gegenvorschlag eingereicht.',
  },
  supplyAccepted: {
    title: 'Liefervertrag angenommen',
    body: '{company} hat Ihren Liefervertrag angenommen.',
  },
  supplyRejected: {
    title: 'Liefervertrag abgelehnt',
    body: 'Ein Angebot für einen Liefervertrag wurde abgelehnt.',
  },
  upgradeApplied: {
    title: 'Gebäudeumbau übernommen',
    body: '{building}: übernommene Layoutänderungen: {changes}.',
  },
  offerClosed: {
    title: 'Ihr Angebot wurde geschlossen',
    body: "'{building}' wurde abgerissen. Ihr Angebot über {price} {currency} ist geschlossen und das Geld zurück auf Ihrem Konto.",
  },
  supplierMerged: {
    title: 'Ihr Lieferant wurde verschmolzen',
    body: '{company} wurde mit einem anderen Unternehmen verschmolzen. Daran gebundene Einkaufseinheiten können dort nicht mehr kaufen (Einheiten, die auch die globale Börse nutzen, kaufen dort weiter). Wählen Sie einen neuen Lieferanten.',
  },
  depositReturned: {
    title: 'Einlage zurückgezahlt',
    body: '{bank} wurde geschlossen. Ihre Einlage von {amount} {currency} liegt auf Konto {account}.',
  },
  advertisingStopped: {
    title: 'Werbung gestoppt',
    body: '{mediaHouse} steht nicht mehr. Ihre dort gebuchten Kampagnen sind gestoppt und kosten nichts. Wählen Sie ein anderes Medienhaus.',
  },
  offerOwnerLeft: {
    title: 'Angebot abgelehnt',
    body: 'Ihr Angebot für {building} wurde storniert, weil der Eigentümer das Spiel verlassen hat. Ihr Geld wurde zurückerstattet.',
  },
  supplyUnitGone: {
    title: 'Liefervertrag beendet',
    body: '{seller} hat die Verkaufseinheit für den Liefervertrag mit {buyer} nicht mehr, daher wurde der Vertrag gekündigt.',
  },
  offerSoldElsewhere: {
    title: 'Ihr Angebot wurde nicht angenommen',
    body: 'Ihr Angebot über {price} {currency} für {building} wurde nicht angenommen (an einen anderen Käufer verkauft).',
  },
  buildingSold: {
    title: 'Gebäude verkauft',
    body: 'Ihr Gebäude {building} wurde für {price} {currency} an {buyer} verkauft.',
  },
  buildingSoldWithDebt: {
    title: 'Gebäude verkauft',
    body: 'Ihr Gebäude {building} wurde für {price} {currency} an {buyer} verkauft. Schuldentilgung: {debt} {debtCurrency}. Nettoerlös: {proceeds} {currency}.',
  },
  offerAccepted: {
    title: 'Angebot angenommen!',
    body: 'Ihr Angebot über {price} {currency} für {building} wurde angenommen. Das Gebäude gehört jetzt {buyer}.',
  },
  offerRejected: {
    title: 'Angebot abgelehnt',
    body: 'Ihr Angebot über {price} {currency} für {building} wurde vom Verkäufer abgelehnt.',
  },
  offerReceived: {
    title: 'Neues Angebot für Ihr Gebäude',
    body: '{buyer} bietet {price} {currency} für {building}.',
  },
  achievementUnlocked: {
    title: 'Erfolg freigeschaltet!',
    body: 'Sie haben das Abzeichen „{badge}“ erhalten. {condition}',
  },
  orderAccountClosed: {
    title: 'Börsenauftrag storniert',
    body: 'Das Konto Ihres Auftrags {symbol} ist geschlossen. Er wurde storniert und das Geld auf Konto {account} zurückgezahlt.',
  },
  orderOnDeposit: {
    title: 'Börsenauftrag storniert',
    body: 'Ihr Auftrag {symbol} lief über eine Bankeinlage, mit der nicht gehandelt werden kann. Er wurde storniert.',
  },
  orderOnDepositReturned: {
    title: 'Börsenauftrag storniert',
    body: 'Ihr Auftrag {symbol} lief über eine Bankeinlage, mit der nicht gehandelt werden kann. Er wurde storniert und das Geld zurückgezahlt.',
  },
  orderAtClosedBank: {
    title: 'Börsenauftrag storniert',
    body: '{bank} wurde geschlossen. Ihr Auftrag {symbol} lief über eine dortige Einlage und wurde storniert.',
  },
  badge: {
    FIRST_MILLION: 'Erste Million',
    MONOPOLIST: 'Monopolist',
    MASTER_TRADER: 'Meisterhändler',
    POWER_MAGNATE: 'Strommagnat',
    CITY_PIONEER: 'Stadtpionier',
    EXPORT_CHAMPION: 'Exportchampion',
    INDUSTRY_LEADER: 'Branchenführer',
    MARKET_DOMINATOR: 'Marktbeherrscher',
    RANK_CLIMBER: 'Aufsteiger',
    LEGENDARY_TYCOON: 'Legendärer Tycoon',
    FIRST_B2B_TRADE: 'Erster B2B-Handel',
    LOAN_MASTER: 'Kreditmeister',
    MEDIA_MOGUL: 'Medienmogul',
    BANK_BARON: 'Bankbaron',
    MARKET_DOMINATOR_V2: 'Marktbeherrscher',
    TOP_RANK: 'Spitzenplatz',
    WEALTH_MILESTONE: 'Vermögensmeilenstein',
  },
  badgeCondition: {
    FIRST_MILLION: 'Ein Gesamtvermögen von 1.000.000 USD ansammeln.',
    MONOPOLIST: 'Gleichzeitig Gebäude in allen drei Städten besitzen.',
    MASTER_TRADER: '100 Börsengeschäfte abschließen.',
    POWER_MAGNATE: 'Ein Kraftwerk besitzen, das mindestens 10 Gebäude versorgt.',
    CITY_PIONEER: 'Als erster Spieler ein Gebäude in einer Stadt errichten.',
    EXPORT_CHAMPION: 'Mit allen Unternehmen 10.000 Produkteinheiten verkaufen.',
    INDUSTRY_LEADER: 'In einer Stadt nach Umsatz auf Platz 1 stehen.',
    MARKET_DOMINATOR: '10 Ticks in Folge mehr als 50 % Marktanteil bei einem Produkt in einer Stadt halten.',
    RANK_CLIMBER: 'Den Ranglistenplatz in einem Steuerjahr um mindestens 10 Plätze verbessern.',
    LEGENDARY_TYCOON: 'Ein Gesamtvermögen von 100.000.000 USD ansammeln.',
    FIRST_B2B_TRADE: 'Ihren ersten B2B-Großhandel abschließen.',
    LOAN_MASTER: 'Die Kreditgeber-Prämie durch ein aktives Kreditgeschäft erfüllen.',
    MEDIA_MOGUL: 'Die Medien-Prämie mit einem aktiven Medienhaus erfüllen.',
    BANK_BARON: 'Die Bankier-Prämie mit fremden Einlagen erfüllen.',
    MARKET_DOMINATOR_V2: 'Die Prämie durch Dominanz in der Unternehmensrangliste erfüllen.',
    TOP_RANK: 'Platz 1 der globalen Rangliste erreichen.',
    WEALTH_MILESTONE: 'Ein persönliches Vermögen von 1.000.000 USD erreichen.',
  },
}
