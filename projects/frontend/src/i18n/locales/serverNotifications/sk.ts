// Server notification texts, keyed by the NotificationText key the game API sends.
export default {
  bankNeedsCapital: {
    title: 'Banke chýba základný kapitál',
    body: '{bank} bola otvorená bez základného kapitálu, preto neprijíma nové vklady ani neposkytuje úvery, kým ho nezaplatíte. Existujúci zákazníci o peniaze neprídu.',
  },
  buildingForeclosed: {
    title: 'Budova prepadla a bola zbúraná',
    body: "'{building}' sa 3 herné dni po nesplatení úveru nepredala. Nehnuteľnosť bola zbúraná. Úhrada dlhu: {debtPaid} {debtCurrency}. Vrátený prebytok: {surplus} {currency}.",
  },
  cityUnlocked: {
    title: '🎉 {city} je teraz odomknuté!',
    body: 'Spoločnosť {company} môžete rozšíriť do mesta {city}.',
  },
  constructionCompleted: {
    title: 'Výstavba dokončená',
    body: '{building} je v prevádzke.',
  },
  dividendReceived: {
    title: 'Dividenda vyplatená',
    body: '{company} vyplatila {amount} {currency} na váš osobný účet ({perShare} {currency} na akciu).',
  },
  dividendReceivedByCompany: {
    title: 'Dividenda vyplatená',
    body: '{owner} dostala {amount} {currency} z dividendy spoločnosti {company}.',
  },
  dividendRejected: {
    title: 'Návrh dividendy zamietnutý',
    body: 'Akcionári zamietli návrh dividendy spoločnosti {company}.',
  },
  dividendPolicyApproved: {
    title: 'Dividendová politika schválená',
    body: 'Dividendová politika spoločnosti {company} sa zmenila na {percent} %.',
  },
  dividendPolicyExpired: {
    title: 'Hlasovanie o dividendovej politike sa skončilo',
    body: 'Návrh dividendovej politiky spoločnosti {company} nezískal väčšinu.',
  },
  dividendCancelledByMerger: {
    title: 'Hlasovanie o dividende zrušené',
    body: '{company} sa zlúčila s inou spoločnosťou, preto bolo hlasovanie o dividende zrušené.',
  },
  dividendApproved: {
    title: 'Návrh dividendy schválený',
    body: 'Návrh dividendy spoločnosti {company} bol schválený a vyplatený v ticku {tick}.',
  },
  dividendOpened: {
    title: 'Nový návrh dividendy',
    body: '{company} navrhla dividendu {perShare} {currency} na akciu. Hlasovanie sa končí v ticku {tick}.',
  },
  recessionWarning: {
    title: 'Varovanie pred recesiou',
    body: 'Očakáva sa recesia (zostávajúce ticky: {ticks}). Zvážte zníženie rizika a udržanie likvidity.',
  },
  commodityShockUp: {
    title: 'Komoditný šok: {resource}',
    body: 'Ceny suroviny {resource} prudko rastú pre napätie v dodávkach.',
  },
  commodityShockDown: {
    title: 'Komoditný šok: {resource}',
    body: 'Ceny suroviny {resource} klesajú pre dočasný prebytok.',
  },
  contractAwarded: {
    title: 'Štátna zákazka pridelená',
    body: "Vaša spoločnosť získala zákazku '{contract}' za {price} {currency} za jednotku.",
  },
  contractDeadline: {
    title: 'Blíži sa termín štátnej zákazky',
    body: "Termín zákazky '{contract}' je v ticku {tick}.",
  },
  loanPaymentMissed: {
    title: 'Zmeškaná splátka úveru',
    body: 'V banke {bank} máte zmeškanú splátku. Po splatnosti: {amount} {currency}. Ak ju nevyriešite, budova {building} bude zabavená (zostávajúce ticky: {ticks}).',
  },
  loanDefault: {
    title: 'Úver nesplácaný',
    body: '{company} nesplatila úver v banke {bank}. Zábezpeka {building} je v exekúcii.',
  },
  productionHaltedInputs: {
    title: 'Výroba zastavená',
    body: '{building} nemôže vyrábať {product}, chýbajú vstupy.',
  },
  productionHaltedPower: {
    title: 'Výroba zastavená',
    body: '{building} nefunguje, lebo v sieti pre ňu neostala elektrina. Pridajte výrobnú kapacitu.',
  },
  mineLowReserve: {
    title: 'Zásoby bane klesajú: {resource}',
    body: 'V bani {building} zostáva menej ako 20 % ložiska. Zostáva: {percent} %.\nNaplánujte náhradné pozemky.',
  },
  mineDepleting: {
    title: 'Baňa sa vyčerpáva: {resource}',
    body: 'Zásoby bane {building} klesli pod 15 % (zostáva {percent} %).',
  },
  mineCritical: {
    title: 'Kritické zásoby bane: {resource}',
    body: 'V bani {building} zostáva menej ako 5 % ložiska. Zostáva: {percent} %.\nEfektivita výroby je výrazne znížená.',
  },
  mineDepleted: {
    title: 'Baňa vyčerpaná: {resource}',
    body: 'Ložisko suroviny {resource} v bani {building} je úplne vyťažené. Ak chcete ťažiť ďalej, kúpte nový banský pozemok.',
  },
  lowBalance: {
    title: 'Nízky zostatok na účte',
    body: 'Zostatok účtu {account} klesol na {balance} {currency} (hranica {threshold} {currency}).',
  },
  lowInventory: {
    title: 'Nízke zásoby na predaj',
    body: '{building} má na sklade verejného predaja len {quantity} jednotiek (hranica {threshold}).',
  },
  loanDueSoon: {
    title: 'Blíži sa splátka úveru',
    body: '{company} čaká splátka (zostávajúce ticky: {ticks}).',
  },
  priceSpike: {
    title: 'Skok trhovej ceny',
    body: 'Predajná cena produktu {product} v meste {city} stúpla za posledný tick o viac ako 30 %.',
  },
  oversupply: {
    title: 'Varovanie pred prebytkom',
    body: 'Uspokojenie dopytu po produkte {product} v meste {city} kleslo pod 30 %.',
  },
  b2bSale: {
    title: 'Predaj B2B uskutočnený',
    body: '{buyer} kúpila {quantity} × {item} z budovy {building}.',
  },
  mineReplenished: {
    title: 'Zásoby bane doplnené: {resource}',
    body: 'Na pozemku {lot} ({city}) sa našlo ďalšie ložisko suroviny {resource}. Na ťažbu je k dispozícii {amount} ton.',
  },
  firstDeliverySeller: {
    title: 'Prvá dodávka zo zmluvy doručená',
    body: '{buyer} prevzala prvú plánovanú zásielku.',
  },
  firstDeliveryBuyer: {
    title: 'Prvá dodávka zo zmluvy doručená',
    body: '{seller} doručila prvú plánovanú zásielku.',
  },
  contractFulfilled: {
    title: 'Dodávateľská zmluva splnená',
    body: 'Dodávateľská zmluva dosiahla posledný dodací tick.',
  },
  penaltyPaid: {
    title: 'Uplatnená zmluvná pokuta',
    body: 'Pokuta za nedodanie: {amount} {currency}.',
  },
  penaltyReceived: {
    title: 'Uplatnená zmluvná pokuta',
    body: 'Pripísaná náhrada: {amount} {currency}.',
  },
  contractWaitingFunds: {
    title: 'Dodávateľská zmluva čaká',
    body: '{buyer} nemá v mene {currency} na celú dodávku od spoločnosti {seller}. Kým sa to nezmení, nič sa neposiela a zmluva sa neodpočítava.',
  },
  contractWaitingUnit: {
    title: 'Dodávateľská zmluva čaká',
    body: '{buyer} nemá nákupnú jednotku na dodávku od spoločnosti {seller}. Kým sa to nezmení, nič sa neposiela a zmluva sa neodpočítava.',
  },
  contractSourceGone: {
    title: 'Dodávateľská zmluva ukončená',
    body: 'Budova, z ktorej {seller} zásobovala spoločnosť {buyer}, už nestojí. Zmluva sa skončila bez pokuty.',
  },
  shipmentSent: {
    title: 'Zásielka doručená',
    body: 'Zásielka dorazila do budovy {destination}: {quantity} × {item} z budovy {source}.',
  },
  shipmentDelivered: {
    title: 'Zásielka doručená',
    body: '{seller} doručila {quantity} × {item} do budovy {destination}.',
  },
  logisticsCost: {
    title: 'Vysoké prepravné náklady',
    body: 'Prepravné dosiahlo {percent} % predajnej ceny pri zásielke do budovy {destination}.',
  },
  governmentContractCompleted: {
    title: 'Štátna zákazka splnená',
    body: "Zákazka '{contract}' je splnená. Pripísaný príjem: {revenue} {currency}.",
  },
  buildingDestroyed: {
    title: 'Budova zbúraná',
    body: "'{building}' bola zbúraná. Na váš účet pribudlo {refund} {currency}.",
  },
  takeover: {
    title: 'Hrozba prevzatia',
    body: '{player} dosiahol podiel {percent} % v spoločnosti {company}.',
  },
  supplyProposed: {
    title: 'Návrh dodávateľskej zmluvy',
    body: '{seller} navrhla dlhodobú dodávateľskú zmluvu.',
  },
  supplyCounter: {
    title: 'Protinávrh dodávateľskej zmluvy',
    body: 'K vašej dodávateľskej zmluve prišiel protinávrh.',
  },
  supplyAccepted: {
    title: 'Dodávateľská zmluva prijatá',
    body: '{company} prijala vašu dodávateľskú zmluvu.',
  },
  supplyRejected: {
    title: 'Dodávateľská zmluva odmietnutá',
    body: 'Ponuka dodávateľskej zmluvy bola odmietnutá.',
  },
  upgradeApplied: {
    title: 'Prestavba budovy dokončená',
    body: '{building}: počet uplatnených zmien usporiadania: {changes}.',
  },
  offerClosed: {
    title: 'Vaša ponuka bola uzavretá',
    body: "'{building}' bola zbúraná. Vaša ponuka {price} {currency} je uzavretá a peniaze sú späť na vašom účte.",
  },
  supplierMerged: {
    title: 'Váš dodávateľ sa zlúčil',
    body: '{company} sa zlúčila s inou spoločnosťou. Nákupné jednotky viazané na ňu od nej už nekúpia (tie, ktoré využívajú aj globálnu burzu, tam nakupujú ďalej). Vyberte nového dodávateľa.',
  },
  depositReturned: {
    title: 'Vklad vrátený',
    body: '{bank} bola zatvorená. Váš vklad {amount} {currency} je na účte {account}.',
  },
  advertisingStopped: {
    title: 'Reklama zastavená',
    body: '{mediaHouse} už nestojí, preto sú vaše kampane v nej zastavené a nič nestoja. Vyberte si iný mediálny dom.',
  },
  offerOwnerLeft: {
    title: 'Ponuka zamietnutá',
    body: 'Vaša ponuka na budovu {building} bola zrušená, lebo jej majiteľ odišiel z hry. Peniaze vám boli vrátené.',
  },
  supplyUnitGone: {
    title: 'Dodávateľská zmluva ukončená',
    body: '{seller} už nemá predajnú jednotku pre zmluvu so spoločnosťou {buyer}, preto bola zmluva zrušená.',
  },
  offerSoldElsewhere: {
    title: 'Vaša ponuka nebola prijatá',
    body: 'Vaša ponuka {price} {currency} za budovu {building} nebola prijatá (budovu kúpil iný záujemca).',
  },
  buildingSold: {
    title: 'Budova predaná',
    body: 'Vaša budova {building} bola predaná spoločnosti {buyer} za {price} {currency}.',
  },
  buildingSoldWithDebt: {
    title: 'Budova predaná',
    body: 'Vaša budova {building} bola predaná spoločnosti {buyer} za {price} {currency}. Splatený dlh: {debt} {debtCurrency}. Čistý výnos: {proceeds} {currency}.',
  },
  offerAccepted: {
    title: 'Ponuka prijatá!',
    body: 'Vaša ponuka {price} {currency} za budovu {building} bola prijatá. Budova patrí spoločnosti {buyer}.',
  },
  offerRejected: {
    title: 'Ponuka zamietnutá',
    body: 'Predávajúci zamietol vašu ponuku {price} {currency} za budovu {building}.',
  },
  offerReceived: {
    title: 'Nová ponuka na vašu budovu',
    body: '{buyer} ponúka {price} {currency} za budovu {building}.',
  },
  achievementUnlocked: {
    title: 'Úspech odomknutý!',
    body: 'Získali ste odznak „{badge}“. {condition}',
  },
  orderAccountClosed: {
    title: 'Burzový pokyn zrušený',
    body: 'Účet vášho pokynu {symbol} je zatvorený. Pokyn bol zrušený a peniaze sa vrátili na účet {account}.',
  },
  orderOnDeposit: {
    title: 'Burzový pokyn zrušený',
    body: 'Váš pokyn {symbol} sa zúčtoval na bankovom vklade, z ktorého sa nedá obchodovať. Bol zrušený.',
  },
  orderOnDepositReturned: {
    title: 'Burzový pokyn zrušený',
    body: 'Váš pokyn {symbol} sa zúčtoval na bankovom vklade, z ktorého sa nedá obchodovať. Bol zrušený a peniaze sa vrátili.',
  },
  orderAtClosedBank: {
    title: 'Burzový pokyn zrušený',
    body: '{bank} bola zatvorená. Váš pokyn {symbol} sa zúčtovával na tamojšom vklade a bol zrušený.',
  },
  badge: {
    FIRST_MILLION: 'Prvý milión',
    MONOPOLIST: 'Monopolista',
    MASTER_TRADER: 'Majster obchodu',
    POWER_MAGNATE: 'Energetický magnát',
    CITY_PIONEER: 'Priekopník mesta',
    EXPORT_CHAMPION: 'Šampión exportu',
    INDUSTRY_LEADER: 'Líder odvetvia',
    MARKET_DOMINATOR: 'Vládca trhu',
    RANK_CLIMBER: 'Stúpajúca hviezda',
    LEGENDARY_TYCOON: 'Legendárny magnát',
    FIRST_B2B_TRADE: 'Prvý obchod B2B',
    LOAN_MASTER: 'Majster úverov',
    MEDIA_MOGUL: 'Mediálny magnát',
    BANK_BARON: 'Bankový barón',
    MARKET_DOMINATOR_V2: 'Vládca trhu',
    TOP_RANK: 'Prvé miesto',
    WEALTH_MILESTONE: 'Míľnik bohatstva',
  },
  badgeCondition: {
    FIRST_MILLION: 'Nazhromaždite majetok 1 000 000 USD.',
    MONOPOLIST: 'Vlastnite budovy vo všetkých troch mestách naraz.',
    MASTER_TRADER: 'Uskutočnite 100 obchodov na burze.',
    POWER_MAGNATE: 'Vlastnite elektráreň, ktorá zásobuje aspoň 10 budov.',
    CITY_PIONEER: 'Postavte ako prvý hráč budovu v niektorom meste.',
    EXPORT_CHAMPION: 'Predajte 10 000 jednotiek výrobkov vo všetkých spoločnostiach.',
    INDUSTRY_LEADER: 'Buďte prvý v tržbách v niektorom meste.',
    MARKET_DOMINATOR: 'Držte viac ako 50 % trhu s výrobkom v meste 10 tickov po sebe.',
    RANK_CLIMBER: 'Zlepšite si umiestnenie o 10 a viac miest za jeden daňový rok.',
    LEGENDARY_TYCOON: 'Nazhromaždite majetok 100 000 000 USD.',
    FIRST_B2B_TRADE: 'Uskutočnite prvý veľkoobchod B2B.',
    LOAN_MASTER: 'Splňte odmenu pre veriteľa aktívnym poskytovaním úverov.',
    MEDIA_MOGUL: 'Splňte odmenu pre majiteľa médií s aktívnym mediálnym domom.',
    BANK_BARON: 'Splňte bankársku odmenu s cudzími vkladmi.',
    MARKET_DOMINATOR_V2: 'Splňte odmenu ovládnutím rebríčka spoločností.',
    TOP_RANK: 'Dosiahnite 1. miesto v celkovom rebríčku.',
    WEALTH_MILESTONE: 'Dosiahnite osobný majetok 1 000 000 USD.',
  },
}
